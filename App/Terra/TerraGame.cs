using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nrtk;

internal sealed record TerraProgress(string Phase, string Actor, string Side, string Effort, bool Ready, string Detail,
    long NowUs = 0, long CompletedDecisions = 0, long ToolCalls = 0, long ToolErrors = 0,
    bool Preparing = false, bool Deciding = false, bool Active = true, TerraWakeCounts? Wakes = null);
internal sealed record TerraWakeCounts(int Mandatory = 0, int Observations = 0, int Freshness = 0,
    int Orders = 0, int Functions = 0, int Timer = 0, int Other = 0, int Summary = 0)
{
    public static TerraWakeCounts For(CommandDecisionWindow? window)
    {
        int mandatory = 0, observations = 0, freshness = 0, orders = 0, functions = 0, timer = 0, other = 0, summary = 0;
        foreach (var reason in window?.Reasons ?? [])
        {
            if (!reason.Immediate) { summary++; continue; }
            if (reason.Mandatory) { mandatory++; continue; }
            if (reason.Kind is "observation" or "region") observations++;
            else if (reason.Kind is "freshness" or "periodic-data") freshness++;
            else if (reason.Kind.StartsWith("operator-order-", StringComparison.Ordinal)) orders++;
            else if (reason.Kind.StartsWith("function", StringComparison.Ordinal)) functions++;
            else if (reason.Kind is "periodic-review" or "time") timer++;
            else other++;
        }
        return new(mandatory, observations, freshness, orders, functions, timer, other, summary);
    }
}
internal sealed record TerraAgentStatus(string Actor, string Side, string Effort, bool Ready, bool Deciding, string? Error);

internal sealed partial class TerraGame : IDisposable
{
    public static readonly ProgramSpec Spec = new("codex-terra", "2", External: true, InitialMemory: "{}");
    public static readonly ProgramSpec LieutenantSpec = new("codex-terra-lieutenant", "2", External: true, InitialMemory: "{}");
    public static bool IsTerra(ProgramSpec spec) => spec.External &&
        (spec.Version == "2" && spec.Id is "codex-terra" or "codex-terra-lieutenant" ||
         spec.Version.StartsWith(ResponsesSession.ContractVersion + "/", StringComparison.Ordinal) &&
         spec.Version.Length > ResponsesSession.ContractVersion.Length + 1 && spec.Id is "chatgpt-terra" or "chatgpt-terra-lieutenant");

    public static ProgramSpec NativeSpec(string model, bool lieutenant = false)
    {
        if (string.IsNullOrWhiteSpace(model) || model.Any(char.IsControl)) throw new ArgumentException("Выберите модель аккаунта ChatGPT.");
        return new(lieutenant ? "chatgpt-terra-lieutenant" : "chatgpt-terra", ResponsesSession.ContractVersion + "/" + model,
            External: true, InitialMemory: "{}");
    }

    public static ProgramSpec LieutenantProgram(ProgramSpec headquarters) => headquarters.Id == "chatgpt-terra"
        ? headquarters with { Id = "chatgpt-terra-lieutenant" } : LieutenantSpec;

    public static TerraProvider ProviderFor(Scenario plan)
    {
        var profiles = plan.Actors.Where(a => IsTerra(a.Program)).ToArray();
        bool native = profiles.Any(a => a.Program.Id.StartsWith("chatgpt-", StringComparison.Ordinal));
        if (native && profiles.Any(a => !a.Program.Id.StartsWith("chatgpt-", StringComparison.Ordinal)))
            throw new InvalidDataException("В одном бою требуется один явно выбранный способ подключения командиров.");
        return native ? TerraProvider.ChatGptPlan : TerraProvider.CodexCli;
    }

    public static string ModelFor(Scenario plan)
    {
        if (ProviderFor(plan) == TerraProvider.CodexCli) return CodexSession.Model;
        var versions = plan.Actors.Where(a => IsTerra(a.Program)).Select(a => a.Program.Version).Distinct().ToArray();
        if (versions.Length != 1) throw new InvalidDataException("У штабов боя должна быть одна выбранная модель ChatGPT.");
        return versions[0][(ResponsesSession.ContractVersion.Length + 1)..];
    }

    internal static string NativeDigest(string model) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes("nrtk/chatgpt-plan/responses/" + ResponsesSession.ContractVersion + "/" + model)));

    sealed class Headquarters(ActorProfile profile, ITerraSession session)
    {
        public ActorProfile Profile = profile;
        public ITerraSession Session = session;
        public Turn? Turn;
        public ProgramReply? Completed;
        public string? Error;
        public bool Active = true;
        public long CompletedDecisions, ToolCalls, ToolErrors;
        public TerraWakeCounts Wakes = new();
    }

    sealed class Turn(string actor, bool preparing, CommandDecisionWindow? window, long playerRevision,
        long mandatoryRevision, long preparationRevision, CancellationToken lifetime)
    {
        public readonly Guid Id = Guid.NewGuid();
        public readonly string Actor = actor;
        public readonly bool Preparing = preparing;
        public readonly CommandDecisionWindow? Window = window;
        public readonly CancellationTokenSource Stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        public readonly List<ActorAction> Actions = [];
        public readonly TaskCompletionSource<ProgramReply> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string> Response = null!;
        public long PlayerRevision = playerRevision, MandatoryRevision = mandatoryRevision,
            PreparationRevision = preparationRevision;
    }

    sealed record ToolRequest(Turn Turn, string Name, JsonElement Args, TaskCompletionSource<object> Reply);
    static readonly JsonElement ReplySchema = TerraToolJson.Schema("""
        {"type":"object","additionalProperties":false,"required":["reason"],"properties":{"reason":{"type":"string"}}}
        """);
    readonly string digest;
    readonly Func<TerraSessionConfiguration, ITerraSession> createSession;
    readonly ResponsesClient? responses;
    readonly Dictionary<string, Headquarters> headquarters = [];
    readonly ConcurrentQueue<ToolRequest> requests = new();
    readonly SemaphoreSlim requested = new(0);
    readonly CancellationTokenSource lifetime = new();
    readonly IProgress<TerraProgress>? progress;
    readonly Action pump;
    readonly Func<bool> busy;
    readonly TerraToolCatalog tools = new();
    Episode episode;
    TerraPreparation? preparation;
    bool disposed;

    TerraGame(Episode episode, string digest, Func<TerraSessionConfiguration, ITerraSession> createSession,
        IProgress<TerraProgress>? progress, ResponsesClient? responses = null)
    {
        this.episode = episode;
        this.digest = digest;
        this.createSession = createSession;
        this.progress = progress;
        this.responses = responses;
        pump = Pump;
        busy = () => Busy;
    }

    public Episode Episode => episode;
    public string? PlanRegistration => responses?.Registration;
    public bool Busy => !disposed && headquarters.Values.Any(h => h.Active && (h.Turn != null || h.Completed != null));
    public TerraAgentStatus[] Agents => headquarters.Values.Where(h => h.Active).Select(h => new TerraAgentStatus(h.Profile.Actor,
        h.Profile.Side, Effort(h.Profile), preparation?.IsReady(h.Profile.Actor) ?? true,
        h.Turn != null, h.Error)).ToArray();
    static string Effort(ActorProfile actor) => actor.Program.Id is "codex-terra-lieutenant" or "chatgpt-terra-lieutenant" ? "medium" : "high";

    static string Digest(string executable)
    {
        using var stream = File.OpenRead(executable);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static Scenario Preset(string mode, Catalog catalog, Scenario pass, string? player) => mode switch
    {
        "grove" => PreparedBattles.Grove(pass, catalog, player),
        "position" => CompetitiveMatches.Position(pass, catalog, player),
        "flag" => CompetitiveMatches.Flag(pass, catalog, player),
        "elimination" => CompetitiveMatches.Elimination(pass, catalog, player),
        "endurance" => PreparedEndurance.Create(pass, catalog, player),
        _ => throw new ArgumentException("Для --terra выберите grove, position, flag, elimination или endurance.")
    };

    public static Scenario Prepare(Scenario plan, Catalog catalog, TerraProvider provider = TerraProvider.CodexCli, string? model = null)
    {
        if (!Enum.IsDefined(provider)) throw new ArgumentException("Выберите способ подключения командиров.");
        var spec = provider == TerraProvider.ChatGptPlan ? NativeSpec(model ?? ResponsesSession.DefaultModel) : Spec;
        string? digest = plan.PlayerSide == null ? null : provider == TerraProvider.ChatGptPlan
            ? NativeDigest(model ?? ResponsesSession.DefaultModel) : Digest(CodexSession.Executable());
        plan = CommandScenarios.Prepare(plan, catalog).ExplicitNetwork(catalog.Builds);
        var nodes = plan.Terminals.ToArray();
        var actors = plan.Actors.Select(a => a with { Program = ProgramSpec.Reference, OpponentFileSha256 = null }).ToList();
        var rights = plan.Permissions.ToList();
        foreach (var team in plan.Actors.GroupBy(a => a.Side))
        {
            string name = $"Штаб {TeamNames.Genitive(team.Key).ToLowerInvariant()}";
            var lead = team.FirstOrDefault(a => a.Superior == null) ?? team.First();
            int index = Array.FindIndex(nodes, n => n.Addresses?.Contains(lead.Actor) == true);
            if (index < 0) throw new InvalidDataException($"Нужен терминал связи для {lead.Actor}.");
            nodes[index] = nodes[index] with { Addresses = [.. nodes[index].Addresses!, name] };
            var targets = team.Where(a => a.ReceiveMail).ToArray();
            if (targets.Length == 0) throw new InvalidDataException("Штабу нужны операторы с личными адресами.");
            actors.Add(new(team.Key, name, "", default, false, false, 15_000_000, false)
            {
                Role = ActorRole.Commander, ReceivePublicObjective = true, Program = spec,
                OpponentFileSha256 = plan.PlayerSide != null && team.Key != plan.PlayerSide ? digest : null,
                Addresses = [.. targets.Select(a => new MailAddress(a.Actor))],
                Feeds = [],
                InitialInfo = "Terra high · самостоятельная подготовка и управление стороной. Операторы исполняют только явно выданные программы."
            });
            foreach (var target in targets) rights.Add(new(new(name, PermissionKind.AssignTask, target.Actor)));
        }
        plan = plan with { Actors = [.. actors], Permissions = [.. rights], Terminals = nodes };
        foreach (string commander in plan.Actors.Where(a => IsTerra(a.Program)).Select(a => a.Actor).ToArray())
            plan = CommandPreparation.Organize(plan, commander, []);
        return plan;
    }

    public static Task<TerraGame> Connect(Episode episode, CancellationToken token, IProgress<TerraProgress>? progress = null,
        PlanSession? planAccount = null)
    {
        if (ProviderFor(episode.Scenario) == TerraProvider.ChatGptPlan)
            return ConnectPlan(episode, new ResponsesClient(planAccount ?? throw new InvalidOperationException(
                "Выберите аккаунт ChatGPT и явно разрешите подключение плана для этого боя.")), token, progress);
        string exe = CodexSession.Executable(), digest = Digest(exe);
        return Connect(episode, digest, configuration =>
        {
            if (Digest(exe) != digest) throw new InvalidDataException("Версия Codex CLI изменилась. Верните исходный файл для продолжения боя.");
            return new CodexSession(exe, configuration);
        }, token, progress);
    }

    internal static async Task<TerraGame> ConnectPlan(Episode episode, ResponsesClient client, CancellationToken token,
        IProgress<TerraProgress>? progress = null)
    {
        if (ProviderFor(episode.Scenario) != TerraProvider.ChatGptPlan)
            throw new InvalidOperationException("Для этого боя выбран другой способ подключения командиров.");
        string model = ModelFor(episode.Scenario);
        var models = await client.Models(token);
        if (!models.Any(m => m.Slug == model))
            throw new InvalidOperationException("Выбранная модель отсутствует в каталоге аккаунта ChatGPT. Выберите доступную модель в подготовке; автоматической замены нет.");
        return await Connect(episode, NativeDigest(model), config => new ResponsesSession(config, client, model), token, progress, client);
    }

    internal static async Task<TerraGame> Connect(Episode episode, string digest,
        Func<TerraSessionConfiguration, ITerraSession> createSession, CancellationToken token,
        IProgress<TerraProgress>? progress = null, ResponsesClient? responses = null)
    {
        var profiles = episode.Scenario.Actors.Where(a => IsTerra(a.Program)).ToArray();
        if (!episode.Scenario.CommandModel || profiles.Length is < 2 or > 12 ||
            profiles.Count(a => a.Program.Id is "codex-terra" or "chatgpt-terra") != 2 || profiles.Any(a =>
                a.Role is not (ActorRole.Commander or ActorRole.Leader) ||
                a.OpponentFileSha256 != null && a.OpponentFileSha256 != digest))
            throw new InvalidDataException("Проверьте состав штабов и сохранённую версию подключения командиров.");
        _ = ModelFor(episode.Scenario);
        var game = new TerraGame(episode, digest, createSession, progress, responses);
        try
        {
            if (!episode.Scenario.CommandOrganizationPrepared) await game.PrepareAll(token);
            else await game.Synchronize(episode.Scenario, token);
            token.ThrowIfCancellationRequested();
            foreach (var actor in game.headquarters.Keys)
            {
                if (!game.episode.CanBind(actor)) throw new InvalidDataException($"Штаб «{actor}» уже подключён.");
                game.episode.Bind(actor, new TerraCommander(game, actor, digest));
            }
            game.episode.CommandRuntimePump = game.pump;
            game.episode.CommandRuntimeBusy = game.busy;
            return game;
        }
        catch { game.Dispose(); throw; }
    }

    TerraSessionConfiguration Configuration(ActorProfile actor) => new(actor.Actor, actor.Side, Effort(actor),
        TerraCommander.Rules + (Effort(actor) == "high" ? "\nТы командир стороны." : "\nТы лейтенант. Личное задание и состав находятся во вводных."), tools.Tools);

    async Task Synchronize(Scenario plan, CancellationToken token)
    {
        var profiles = plan.Actors.Where(a => IsTerra(a.Program) &&
            (preparation != null || episode.CommandActorActive(a.Actor))).ToDictionary(a => a.Actor);
        foreach (string actor in headquarters.Keys.Except(profiles.Keys).ToArray())
        {
            Close(headquarters[actor]);
            headquarters.Remove(actor);
        }
        var start = new List<Task>();
        foreach (var (actor, profile) in profiles)
        {
            if (headquarters.TryGetValue(actor, out var existing) && existing.Active) { existing.Profile = profile; continue; }
            headquarters.Remove(actor);
            var h = new Headquarters(profile, createSession(Configuration(profile)));
            headquarters.Add(actor, h);
            Report(h, "Подключение", false, "Открываем отдельный изолированный сеанс.");
            start.Add(StartSession(h, token));
        }
        await Task.WhenAll(start);
    }

    async Task StartSession(Headquarters h, CancellationToken token)
    {
        await h.Session.Start(token);
        Report(h, "Подключён", false, responses == null ? "Изолированный сеанс подтвердил модель и уровень рассуждения." :
            "Модель выбрана по каталогу аккаунта. Раздельный контекст штаба готов к первому запросу.");
    }

    async Task PrepareAll(CancellationToken token)
    {
        using var draft = new TerraPreparation(episode);
        preparation = draft;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            await Synchronize(draft.Scenario, token);
            Pump();
            foreach (var h in headquarters.Values)
                if (!draft.IsReady(h.Profile.Actor) && h.Turn == null)
                    Begin(h, draft.Episode.View(h.Profile.Actor), true);
            if (draft.AllReady && headquarters.Values.All(h => h.Turn == null)) break;
            var responses = headquarters.Values.Where(h => h.Turn != null).Select(h => h.Turn!.Response).Cast<Task>().ToList();
            using var wake = CancellationTokenSource.CreateLinkedTokenSource(token);
            var incoming = requested.WaitAsync(wake.Token);
            responses.Add(incoming);
            try { await Task.WhenAny(responses).WaitAsync(token); }
            finally
            {
                wake.Cancel();
                // Retire this waiter before it can consume a later tool's signal.
                try { await incoming; }
                catch (OperationCanceledException) when (wake.IsCancellationRequested) { }
            }
            Pump();
            if (headquarters.Values.FirstOrDefault(h => h.Error != null) is { } failed)
            {
                string name = episode.PlayerSide is { } side && failed.Profile.Side != side
                    ? "Командование другой стороны" : failed.Profile.Actor;
                throw new IOException($"{name}: {failed.Error}");
            }
        }
        var actions = draft.Scenario.Actors.Where(a => prepared.ContainsKey(a.Actor))
            .Select(a => new PreparedCommandActions(a.Actor, [.. prepared[a.Actor]], draft.Episode.PlayerMessageRevision(a.Actor),
                draft.Episode.CommandMandatoryRevision(a.Actor))).ToArray();
        episode = draft.Freeze(actions);
        foreach (var actor in episode.Scenario.Actors)
            if (preparedAcknowledgments.TryGetValue(actor.Actor, out var acknowledgment))
                episode.AcknowledgePlayerMessages(actor.Actor, acknowledgment.ThroughRevision, acknowledgment.Response, acknowledgment.Blocked);
        preparation = null;
        foreach (var h in headquarters.Values) Report(h, "Подготовка завершена", true, "Актуальные вводные подтверждены. Часы ещё не запущены.");
    }

    void Report(Headquarters h, string phase, bool ready, string detail) => progress?.Report(new(phase,
        h.Profile.Actor, h.Profile.Side, Effort(h.Profile), ready, detail, Current.NowUs,
        h.CompletedDecisions, h.ToolCalls, h.ToolErrors, preparation != null, h.Active && h.Turn != null, h.Active, h.Wakes));

    public bool CanReconnect(string actor) => !disposed && !episode.Finished && !episode.TechnicallyStopped &&
        headquarters.TryGetValue(actor, out var h) && h.Active && h.Error != null;

    public bool CanDisconnect(string actor) => !disposed && !episode.Finished && !episode.TechnicallyStopped &&
        headquarters.TryGetValue(actor, out var h) && h.Active && h.Error == null;

    public void Disconnect(string actor)
    {
        if (!CanDisconnect(actor)) throw new InvalidOperationException("Отключение этого штаба недоступно.");
        var h = headquarters[actor];
        long? attempt = h.Turn?.Window?.Attempt ?? h.Completed?.Actions
            .FirstOrDefault(a => a.CommandDecisionCompleted != null)?.CommandDecisionCompleted?.Attempt;
        if (attempt is { } number) episode.CompleteCommandDecision(actor, number, false);
        h.Error = "Штаб отключён пользователем. Для продолжения переподключите Codex.";
        episode.RecordCommandSessionError(actor, h.Error, disconnected: true);
        h.Turn?.Completion.TrySetException(new IOException(h.Error));
        Close(h);
    }

    public async Task Reconnect(string actor, CancellationToken token)
    {
        if (!CanReconnect(actor)) throw new InvalidOperationException("Переподключение этого штаба недоступно.");
        var previous = headquarters[actor];
        responses?.Resume();
        var next = createSession(Configuration(previous.Profile));
        try
        {
            await next.Start(token);
            token.ThrowIfCancellationRequested();
            if (!CanReconnect(actor)) throw new OperationCanceledException("Вызов штаба уже изменился.");
            Close(previous);
            headquarters[actor] = new(previous.Profile, next) { CompletedDecisions = previous.CompletedDecisions,
                ToolCalls = previous.ToolCalls, ToolErrors = previous.ToolErrors, Wakes = previous.Wakes };
        }
        catch { next.Dispose(); throw; }
    }

    static void Close(Headquarters h)
    {
        h.Turn?.Stop.Cancel();
        h.Turn?.Completion.TrySetCanceled();
        h.Session.Dispose();
        h.Turn = null;
        h.Completed = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lifetime.Cancel();
        if (episode.CommandRuntimePump == pump) episode.CommandRuntimePump = null;
        if (episode.CommandRuntimeBusy == busy) episode.CommandRuntimeBusy = null;
        foreach (var h in headquarters.Values) Close(h);
        headquarters.Clear();
        while (requests.TryDequeue(out var request)) request.Reply.TrySetCanceled();
    }
}
