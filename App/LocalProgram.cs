using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nrtk;

// Executable paths come only from the current user's explicit selections.
// The scenario contains the program's advertised contract, never a command.
public sealed class LocalProgram : IActorProgram, IDisposable
{
    private readonly string executable;
    private readonly ActorProfile actor;
    private readonly CancellationTokenSource closed = new();
    private readonly CancellationTokenRegistration owner;
    private readonly SemaphoreSlim gate = new(1);
    private Connection? connection;
    public string? FileSha256 { get; private set; }
    public const string StopWarning = "Не удалось остановить локальный процесс.";
    private volatile bool stopFailed;
    public bool StopFailed => stopFailed;

    private LocalProgram(string executable, ActorProfile actor, CancellationToken token)
    {
        this.executable = executable;
        this.actor = actor;
        // Keep the owner's cancellation live even while other actors are
        // preparing or the UI has not yet received the completed task.
        owner = token.Register(closed.Cancel);
    }

    private static string Digest(string executable)
    {
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new InvalidDataException("Укажите полный путь к исполняемому файлу программы.");
        using var file = File.OpenRead(executable);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    public static Task<(ProgramSpec Spec, string FileSha256)> ProbeAsync(string executable, ActorRole role,
        CancellationToken token = default) =>
        Task.Run(async () =>
        {
            string digest = Digest(executable);
            using var probe = new Connection(executable, token);
            return (await probe.Initialize(role, token), digest);
        }, token);

    public static Task<LocalProgram> OpenAsync(string executable, ActorProfile actor, string? memory,
        CancellationToken token = default) => Task.Run(async () =>
    {
        var agent = new LocalProgram(executable, actor, token);
        try
        {
            agent.connection = await agent.Connect(memory, token);
            token.ThrowIfCancellationRequested();
            return agent;
        }
        catch
        {
            agent.Dispose();
            throw;
        }
    }, token);

    public static async Task<Dictionary<string, LocalProgram>> PrepareAsync(IReadOnlyList<ActorProfile> actors,
        IReadOnlyDictionary<string, string> executables, Func<string, string?> memory, CancellationToken token = default)
    {
        var local = actors.Where(a => a.Program.External).ToArray();
        foreach (var actor in local)
            if (!executables.ContainsKey(actor.Actor))
                throw new InvalidDataException($"Выберите доверенный файл программы для актора «{actor.Actor}».");
        if (executables.Count != local.Length)
            throw new InvalidDataException("Проверьте список акторов с локальными программами.");

        var selected = local.Select(a => (actor: a, path: executables[a.Actor], state: memory(a.Actor))).ToArray();
        var pending = selected.Select(s => OpenAsync(s.path, s.actor, s.state, token)).ToArray();
        try
        {
            var programs = await Task.WhenAll(pending).ConfigureAwait(false);
            return programs.ToDictionary(p => p.actor.Actor);
        }
        catch
        {
            foreach (var task in pending)
                if (task.IsCompletedSuccessfully) task.Result.Dispose();
            throw;
        }
    }

    private async Task<Connection> Connect(string? memory, CancellationToken token)
    {
        if (!actor.Program.External || (memory == null) != (actor.Program.InitialMemory == null))
            throw new InvalidDataException($"Проверьте программу и память актора «{actor.Actor}».");
        Connection? pipe = null;
        try
        {
            // Recheck on every process launch, including reconnects after a failed attempt.
            if (actor.OpponentFileSha256 is { } original)
            {
                string actual = Digest(executable);
                if (actual != original)
                    throw new InvalidDataException("Выберите исходный файл программы без изменений.");
                FileSha256 = actual;
            }
            pipe = new Connection(executable, closed.Token, this);
            await pipe.Initialize(actor.Role, token, actor.Program, memory);
            return pipe;
        }
        catch (Exception e)
        {
            pipe?.Dispose();
            token.ThrowIfCancellationRequested();
            throw new InvalidDataException($"Программа актора «{actor.Actor}». {e.Message}", e);
        }
    }

    // A cancelled attempt may still be closing its pipes when the next one starts.
    public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) =>
        new(Task.Run(async () =>
        {
            using var active = CancellationTokenSource.CreateLinkedTokenSource(token, closed.Token);
            await gate.WaitAsync(active.Token);
            try
            {
                if (call.Id.Actor != actor.Actor || call.Input.Actor != actor.Actor)
                    throw new InvalidDataException("Вызов предназначен другому актору.");
                connection ??= await Connect(call.Memory, active.Token);
                return await connection.Decide(call, actor.Program, active.Token);
            }
            catch
            {
                connection?.Dispose();
                connection = null;
                active.Token.ThrowIfCancellationRequested();
                throw;
            }
            finally { gate.Release(); }
        }, token));

    public void Dispose()
    {
        closed.Cancel();
        owner.Dispose();
        _ = CloseAsync();
    }

    private async Task CloseAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try { connection?.Dispose(); }
        finally
        {
            connection = null;
            gate.Release();
        }
    }

    private sealed class Connection : IDisposable
    {
        private sealed record Hello(int Protocol, ActorRole Role, string Id, string Version, bool AcceptsText,
            string? InitialMemory, int? MaxInputBytes = null);
        private sealed record Restored(bool Ready);
        private sealed record Response(CallId Id, JsonElement? Reply = null);

        private const int MaxReplyBytes = 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new(false, true);
        private readonly Lock launch = new();
        private readonly LocalProgram? agent;
        private bool stopRequested;
        private readonly Process process;
        private readonly CancellationTokenRegistration shutdown;
        private readonly byte[] buffer = new byte[4096];
        private int start, end;
        private string? knownMap;

        public Connection(string executable, CancellationToken closed, LocalProgram? agent = null)
        {
            this.agent = agent;
            if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
                throw new InvalidDataException("Укажите полный путь к исполняемому файлу программы.");
            // On scene exit the host may stop before an awaited read unwinds.
            // Synchronize cancellation with launch so it cannot miss a new PID.
            shutdown = closed.Register(Stop);
            try
            {
                lock (launch)
                {
                    closed.ThrowIfCancellationRequested();
                    process = Process.Start(new ProcessStartInfo(executable)
                    {
                        UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }) ?? throw new InvalidDataException("Не удалось запустить программу.");
                }
            }
            catch (Exception e)
            {
                shutdown.Dispose();
                if (e is Win32Exception)
                    throw new InvalidDataException("Не удалось запустить программу. Проверьте файл и право на исполнение.", e);
                throw;
            }
            _ = DrainErrors(process.StandardError.BaseStream);
        }

        private static async Task DrainErrors(Stream errors)
        {
            try { await errors.CopyToAsync(Stream.Null); }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        public async Task<ProgramSpec> Initialize(ActorRole role, CancellationToken token,
            ProgramSpec? expected = null, string? memory = null)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                await Write(new { Protocol = 1, Role = role }, null, deadline.Token);
                var hello = await Read<Hello>(deadline.Token);
                if (hello.Protocol != 1 || hello.Role != role)
                    throw new InvalidDataException("Программа не поддерживает роль или версию протокола.");
                var spec = new ProgramSpec(hello.Id, hello.Version, true, hello.AcceptsText,
                    hello.InitialMemory, hello.MaxInputBytes);
                spec.Validate();
                if (expected != null && expected != spec)
                    throw new InvalidDataException("Программа, версия или возможности отличаются от выбранных.");
                if (memory != null)
                {
                    await Write(new { Restore = memory }, null, deadline.Token);
                    if (!(await Read<Restored>(deadline.Token)).Ready)
                        throw new InvalidDataException("Программа не смогла восстановить память.");
                }
                return spec;
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }
            catch (OperationCanceledException)
            {
                throw new InvalidDataException("Программа не завершила проверку за 5 с.");
            }
        }

        public async Task<ProgramReply> Decide(ProgramCall call, ProgramSpec spec, CancellationToken token)
        {
            // A new process (including a retry after disconnect) has no map cache.
            // Count its initial geography against the same input limit as the decision.
            if (call.Input.Map is { } map && knownMap != map.MapId)
            {
                var first = new { call.Id, call.Input, call.Memory, Geography = new Terrain(map.MapId).Geography() };
                await Write(first, spec.MaxInputBytes, token);
                knownMap = map.MapId;
            }
            else await Write(call, spec.MaxInputBytes, token);
            while (true)
            {
                var response = await Read<Response>(token);
                var id = response.Id;
                if (id == call.Id)
                {
                    if (response.Reply is not { } reply)
                        throw new InvalidDataException("В ответе программы нет решения.");
                    if (Overflows(reply))
                        throw new InvalidDataException("Число в ответе программы вне допустимого диапазона.");
                    return Parse<ProgramReply>(reply.GetRawText());
                }
                if (id.Session != call.Id.Session || id.Actor != call.Id.Actor || id.Cycle < 1 || id.Attempt < 1 ||
                    id.Cycle > call.Id.Cycle || id.Cycle == call.Id.Cycle && id.Attempt > call.Id.Attempt)
                    throw new InvalidDataException("Ответ программы относится к другому вызову.");
                // A duplicate of a closed call cannot change the current attempt.
            }
        }

        // JSON allows exponents that deserialize as infinity. Even refused
        // requests must remain serializable in the decision journal.
        private static bool Overflows(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Number => !value.TryGetDouble(out var number) || !double.IsFinite(number),
            JsonValueKind.Array => value.EnumerateArray().Any(Overflows),
            JsonValueKind.Object => value.EnumerateObject().Any(field => Overflows(field.Value)),
            _ => false
        };

        private async Task Write<T>(T value, int? limit, CancellationToken token) where T : class
        {
            byte[] bytes = Utf8.GetBytes(Scenario.Write(value) + "\n");
            if (bytes.Length - 1 > limit)
                throw new InvalidDataException($"Вход решения занимает {bytes.Length - 1} Б при пределе программы {limit} Б.");
            try { await process.StandardInput.BaseStream.WriteAsync(bytes, token); }
            catch (IOException e) { throw new InvalidDataException("Программа закрыла канал ввода.", e); }
        }

        private async Task<T> Read<T>(CancellationToken token) where T : class
        {
            using var line = new MemoryStream();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (start == end)
                {
                    start = 0;
                    end = await process.StandardOutput.BaseStream.ReadAsync(buffer, token);
                    if (end == 0) throw new InvalidDataException("Программа закрыла вывод до конца строки ответа.");
                }
                int lf = Array.IndexOf(buffer, (byte)'\n', start, end - start);
                int count = (lf < 0 ? end : lf) - start;
                if (line.Length + count > MaxReplyBytes)
                    throw new InvalidDataException($"Ответ программы превышает {MaxReplyBytes} Б.");
                line.Write(buffer, start, count);
                start += count;
                if (lf < 0) continue;
                start++;
                try { return Parse<T>(Utf8.GetString(line.GetBuffer(), 0, (int)line.Length)); }
                catch (DecoderFallbackException e) { throw new InvalidDataException("Ответ программы не в UTF-8.", e); }
            }
        }

        private static T Parse<T>(string text) where T : class
        {
            try { return Scenario.Read<T>(text); }
            catch (JsonException e) { throw new InvalidDataException($"Не удалось разобрать JSON программы ({e.Path}).", e); }
        }

        private void Stop()
        {
            lock (launch)
            {
                // Cancellation and pipe disposal can both reach this process.
                if (stopRequested) return;
                stopRequested = true;
                try { process?.Kill(); }
                catch (InvalidOperationException) { } // already exited
                catch (Win32Exception)
                {
                    // Never let native failure escape a cancellation callback or expose the command.
                    if (agent != null) agent.stopFailed = true;
                    Console.Error.WriteLine(StopWarning);
                }
            }
        }

        public void Dispose()
        {
            Stop();
            shutdown.Dispose();
            process.StandardInput.Dispose();
            process.StandardOutput.Dispose();
            process.StandardError.Dispose();
            process.Dispose();
        }
    }
}
