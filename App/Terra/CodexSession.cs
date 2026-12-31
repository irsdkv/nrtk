using System.Diagnostics;
using System.Text.Json;

namespace Nrtk;

// One ephemeral model session per commander. The game is the only caller and permits
// one outstanding turn per session. No shell, tool approvals or file arguments.
internal sealed class CodexSession : ITerraSession
{
    internal const string Model = "gpt-6.1-terra";
    readonly TerraSessionConfiguration configuration;
    string Effort => configuration.Effort;
    readonly Process process;
    readonly DirectoryInfo directory;
    readonly CancellationTokenSource lifetime = new();
    string thread = "";
    int sequence;

    public static string Executable()
    {
        var file = OperatingSystem.IsWindows() ? "codex.exe" : "codex";
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).AsEnumerable();
        if (OperatingSystem.IsMacOS()) paths = paths.Concat([
            "/opt/homebrew/bin", "/usr/local/bin",
            "/Applications/ChatGPT.app/Contents/Resources/codex-cli/CodexCLI.app/Contents/MacOS"]);
        foreach (var path in paths)
            if (Path.IsPathFullyQualified(path) && File.Exists(Path.Combine(path, file))) return Path.Combine(path, file);
        throw new FileNotFoundException("Нужен Codex CLI 0.179.0 или новее: в PATH, стандартной установке Homebrew или приложении ChatGPT. Выполните codex login перед запуском.");
    }

    public CodexSession(string exe, TerraSessionConfiguration configuration)
    {
        this.configuration = configuration;
        if (configuration.Effort is not ("high" or "medium"))
            throw new ArgumentException("Нужен уровень рассуждения high или medium.", nameof(configuration));
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string key in start.Environment.Keys.ToArray())
            if (key.StartsWith("CODEX_") && key != "CODEX_HOME") start.Environment.Remove(key);
        start.Environment["RUST_LOG"] = "error";
        var args = start.ArgumentList;
        void Option(string option) { args.Add("-c"); args.Add(option); }
        foreach (string arg in new[] { "--no-daemon", "app-server", "--listen", "stdio://" }) args.Add(arg);
        foreach (string feature in new[] { "multi_agent_v2", "apps", "plugins", "hooks", "memories",
                     "shell_tool", "unified_exec", "code_mode", "skill_mcp_dependency_install" })
        { args.Add("--disable"); args.Add(feature); }
        foreach (string option in new[] { "agents.enabled=false", $"model=\"{Model}\"",
                     $"model_reasoning_effort=\"{Effort}\"", "web_search=\"disabled\"", "approval_policy=\"never\"",
                     "sandbox_mode=\"read-only\"", "history.persistence=\"none\"" }) Option(option);

        directory = Directory.CreateTempSubdirectory("nrtk-terra-");
        start.WorkingDirectory = directory.FullName;
        args.Add("--log-dir"); args.Add(directory.FullName);
        try
        {
            process = Process.Start(start) ?? throw new IOException("Не удалось запустить Codex CLI.");
            process.BeginErrorReadLine();
        }
        catch { directory.Delete(true); throw; }
    }

    public async Task Start(CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await Call("initialize", new { capabilities = new { experimentalApi = true },
            clientInfo = new { name = "nrtk", title = "NRTK", version = "1" } }, token).ConfigureAwait(false);
        await Write(new { method = "initialized" }, token).ConfigureAwait(false);
        var models = await Call("model/list", new { limit = 100 }, token).ConfigureAwait(false);
        if (!models.GetProperty("data").EnumerateArray().Any(m => m.GetProperty("model").GetString() == Model &&
            m.GetProperty("supportedReasoningEfforts").EnumerateArray().Any(e => e.GetProperty("reasoningEffort").GetString() == Effort)))
            throw new InvalidOperationException($"Terra {Effort} недоступна. Проверьте codex login и доступ к модели.");
        var response = await Call("thread/start", new { model = Model, ephemeral = true, isolatedDynamicTools = true,
            dynamicTools = configuration.Tools.Select(t => new { type = "function", name = t.Name,
                description = t.Description, inputSchema = t.Parameters }).ToArray(),
            environments = Array.Empty<object>(), approvalPolicy = "never",
            sandbox = "read-only", cwd = directory.FullName, baseInstructions = configuration.Instructions,
            developerInstructions = "Используй только инструменты игры. Не используй файлы, оболочку, сеть или делегирование. В конце верни JSON по схеме.",
            config = new { model_reasoning_effort = Effort } }, token).ConfigureAwait(false);
        ConfirmIsolated(response, Effort);
        thread = response.GetProperty("thread").GetProperty("id").GetString()!;
    }

    // Codex 0.179.0+ must positively confirm its dynamic-only startup policy.
    // No battle briefing is sent before this check; old/ignored fields fail closed.
    internal static void ConfirmIsolated(JsonElement response, string expectedEffort = "high")
    {
        static bool Empty(JsonElement parent, string key) => parent.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0;
        if (!response.TryGetProperty("model", out var model) || model.GetString() != Model ||
            !response.TryGetProperty("reasoningEffort", out var effort) || effort.GetString() != expectedEffort ||
            !response.TryGetProperty("isolatedDynamicTools", out var isolated) || isolated.ValueKind != JsonValueKind.True ||
            !response.TryGetProperty("thread", out var session) || session.ValueKind != JsonValueKind.Object ||
            !session.TryGetProperty("ephemeral", out var ephemeral) || ephemeral.ValueKind != JsonValueKind.True ||
            !Empty(session, "environments") || !Empty(response, "instructionSources"))
            throw new InvalidOperationException($"Codex CLI не подтвердил изолированную Terra {expectedEffort}. Нужна версия 0.179.0 или новее с поддержкой isolatedDynamicTools.");
    }

    public async Task<string> Decide(TerraSessionTurn turn, CancellationToken cancel)
    {
        // Transport startup has a technical timeout; model reasoning does not.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancel);
        var token = stop.Token;
        var began = await Call("turn/start", new { threadId = thread, model = Model, effort = Effort,
            input = new[] { new { type = "text", text = turn.Text } }, outputSchema = turn.Schema }, token).ConfigureAwait(false);
        var turnId = began.GetProperty("turn").GetProperty("id").GetString();
        string? answer = null;
        while (true)
        {
            var line = await Read(token).ConfigureAwait(false);
            if (!line.TryGetProperty("method", out var method)) continue;
            string? name = method.GetString();
            if (line.TryGetProperty("id", out var request))
            {
                if (name != "item/tool/call" || !line.TryGetProperty("params", out var tool) ||
                    tool.GetProperty("threadId").GetString() != thread ||
                    tool.GetProperty("turnId").GetString() != turnId ||
                    tool.TryGetProperty("namespace", out var space) && space.ValueKind != JsonValueKind.Null)
                    throw new IOException("Codex запросил недопустимый инструмент или другой сеанс.");
                string toolName = tool.GetProperty("tool").GetString()!;
                if (!configuration.Tools.Any(t => t.Name == toolName))
                    throw new IOException("Codex запросил инструмент вне каталога игры.");
                object result = await turn.Tool(toolName, tool.GetProperty("arguments").Clone()).WaitAsync(token).ConfigureAwait(false);
                await Write(new { id = request.Clone(), result = new { success = true,
                    contentItems = new[] { new { type = "inputText", text = JsonSerializer.Serialize(result, TerraToolJson.Options) } } } }, token).ConfigureAwait(false);
                continue;
            }
            if (!line.TryGetProperty("params", out var p) ||
                !p.TryGetProperty("threadId", out var t) || t.GetString() != thread) continue;
            if (name == "turn/completed" && p.GetProperty("turn").GetProperty("id").GetString() == turnId)
            {
                if (p.GetProperty("turn").GetProperty("status").GetString() == "completed" && answer != null) return answer;
                throw new IOException("Terra не ответила. Проверьте вход в Codex, сеть и лимиты.");
            }
            if (name == "item/completed" && p.GetProperty("turnId").GetString() == turnId &&
                p.GetProperty("item").GetProperty("type").GetString() == "agentMessage")
                answer = p.GetProperty("item").GetProperty("text").GetString();
        }
    }

    async Task Write(object value, CancellationToken token) =>
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(value).AsMemory(), token).ConfigureAwait(false);

    async Task<JsonElement> Read(CancellationToken token)
    {
        var line = await process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false)
            ?? throw new IOException("Codex CLI завершился. Проверьте версию и вход через codex login.");
        var message = JsonSerializer.Deserialize<JsonElement>(line);
        if (message.TryGetProperty("method", out var method) && method.GetString() == "model/rerouted")
            throw new IOException("Codex запросил инструмент или смену модели. Решение отклонено.");
        return message;
    }

    async Task<JsonElement> Call(string method, object parameters, CancellationToken token)
    {
        int id = ++sequence;
        await Write(new { id, method, @params = parameters }, token).ConfigureAwait(false);
        while (true)
        {
            var reply = await Read(token).ConfigureAwait(false);
            if (reply.TryGetProperty("method", out _) && reply.TryGetProperty("id", out _))
                throw new IOException("Codex запросил инструмент вне активного решения.");
            if (!reply.TryGetProperty("id", out var tag) || tag.GetInt32() != id) continue;
            if (!reply.TryGetProperty("result", out var result))
                throw new IOException($"Codex CLI отклонил {method}. Проверьте версию, вход и доступ к Terra.");
            return result;
        }
    }

    public void Dispose()
    {
        if (lifetime.IsCancellationRequested) return;
        lifetime.Cancel();
        try
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(800)) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        finally
        {
            process.Dispose();
            try { directory.Delete(true); } catch (IOException) { }
        }
    }
}
