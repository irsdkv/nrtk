using System.Diagnostics;
using System.Text.Json;

namespace Nrtk;

// One ephemeral model session per side. The game is the only caller and permits
// one outstanding turn per session. No shell, tool approvals or file arguments.
internal sealed class CodexSession : ITerraSession
{
    const string Model = "gpt-6.1-terra", Effort = "medium";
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

    public CodexSession(string exe)
    {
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
                     "model_reasoning_effort=\"medium\"", "web_search=\"disabled\"", "approval_policy=\"never\"",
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
            throw new InvalidOperationException("Terra medium недоступна. Проверьте codex login и доступ к модели.");
        var response = await Call("thread/start", new { model = Model, ephemeral = true, isolatedDynamicTools = true,
            dynamicTools = Array.Empty<object>(), environments = Array.Empty<object>(), approvalPolicy = "never",
            sandbox = "read-only", cwd = directory.FullName, baseInstructions = TerraCommander.Rules,
            developerInstructions = "Только JSON. Не используй инструменты, файлы, программы и делегирование.",
            config = new { model_reasoning_effort = Effort } }, token).ConfigureAwait(false);
        ConfirmIsolated(response);
        thread = response.GetProperty("thread").GetProperty("id").GetString()!;
    }

    // Codex 0.179.0+ must positively confirm its dynamic-only startup policy.
    // No battle briefing is sent before this check; old/ignored fields fail closed.
    internal static void ConfirmIsolated(JsonElement response)
    {
        static bool Empty(JsonElement parent, string key) => parent.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0;
        if (!response.TryGetProperty("model", out var model) || model.GetString() != Model ||
            !response.TryGetProperty("reasoningEffort", out var effort) || effort.GetString() != Effort ||
            !response.TryGetProperty("isolatedDynamicTools", out var isolated) || isolated.ValueKind != JsonValueKind.True ||
            !response.TryGetProperty("thread", out var session) || session.ValueKind != JsonValueKind.Object ||
            !session.TryGetProperty("ephemeral", out var ephemeral) || ephemeral.ValueKind != JsonValueKind.True ||
            !Empty(session, "environments") || !Empty(response, "instructionSources"))
            throw new InvalidOperationException("Codex CLI не подтвердил изолированную Terra medium. Нужна версия 0.179.0 или новее с поддержкой isolatedDynamicTools.");
    }

    public async Task<string> Decide(string text, JsonElement schema)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var began = await Call("turn/start", new { threadId = thread, model = Model, effort = Effort,
            input = new[] { new { type = "text", text } }, outputSchema = schema }, token).ConfigureAwait(false);
        var turnId = began.GetProperty("turn").GetProperty("id").GetString();
        string? answer = null;
        while (true)
        {
            var line = await Read(token).ConfigureAwait(false);
            if (!line.TryGetProperty("method", out var method) || !line.TryGetProperty("params", out var p) ||
                !p.TryGetProperty("threadId", out var t) || t.GetString() != thread) continue;
            if (method.GetString() == "turn/completed" && p.GetProperty("turn").GetProperty("id").GetString() == turnId)
            {
                if (p.GetProperty("turn").GetProperty("status").GetString() == "completed" && answer != null) return answer;
                throw new IOException("Terra не ответила. Проверьте вход в Codex, сеть и лимиты.");
            }
            if (method.GetString() == "item/completed" && p.GetProperty("turnId").GetString() == turnId &&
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
        if (message.TryGetProperty("method", out var method) &&
            (message.TryGetProperty("id", out _) || method.GetString() == "model/rerouted"))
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
