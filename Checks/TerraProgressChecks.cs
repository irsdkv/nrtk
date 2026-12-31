using System.Globalization;
using System.Text.Json;

namespace Nrtk;

static class TerraProgressChecks
{
    sealed class Session(TerraSessionConfiguration configuration,
        Func<TerraSessionConfiguration, TerraSessionTurn, Task<string>> decide) : ITerraSession
    {
        public Task Start(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
        public Task<string> Decide(TerraSessionTurn turn, CancellationToken token) => decide(configuration, turn);
        public void Dispose() { }
    }

    sealed class Progress : IProgress<TerraProgress>
    {
        public readonly List<TerraProgress> Values = [];
        public readonly List<string> Lines = [];
        readonly TerraHeadlessProgress console;
        public Progress() => console = new(Lines.Add);
        public void Report(TerraProgress value) { Values.Add(value); console.Report(value); }
    }

    static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, TerraToolJson.Options);
    static Task<object> Tool(TerraSessionTurn turn, string name, object args) => turn.Tool(name, Json(args));

    public static void Run()
    {
        ConsolePrivacy();
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var plan = TerraGame.Prepare(PreparedBattles.Grove(pass, catalog, null), catalog);
        var root = plan.Actors.First(a => a.Program == TerraGame.Spec);
        var member = plan.Actors.First(a => a.Side == root.Side && a.ReceiveMail && a.CanDrive);
        var progress = new Progress();
        int rootTurns = 0;
        bool corrected = false, errorsAvailable = true, helpAvailable = false;
        async Task<string> Decide(TerraSessionConfiguration configuration, TerraSessionTurn turn)
        {
            Check.That(configuration.Tools.Any(t => t.Name == "help") && configuration.Tools.Any(t => t.Name == "ready") &&
                configuration.Tools.Any(t => t.Name == "issue"), "The actual session receives the live help/readiness/program catalog.");
            if (configuration.Actor == root.Actor)
            {
                rootTurns++;
                if (rootTurns == 1)
                {
                    var help = Json(await Tool(turn, "help", new { name = "preview" }));
                    helpAvailable = help.GetProperty("ok").GetBoolean() && help.GetProperty("result").ValueKind == JsonValueKind.Object;
                    for (int i = 0; i < 64; i++)
                    {
                        var error = Json(await Tool(turn, "preview", new { recipient = member.Actor, id = "bad", revision = 1,
                            program = new { vehicle = member.Vehicle } }));
                        errorsAvailable &= !error.GetProperty("ok").GetBoolean() &&
                            !string.IsNullOrWhiteSpace(error.GetProperty("error").GetProperty("message").GetString()) &&
                            !string.IsNullOrWhiteSpace(error.GetProperty("error").GetProperty("suggestion").GetString()) &&
                            !string.IsNullOrWhiteSpace(error.GetProperty("error").GetProperty("help").GetString());
                    }
                    var issue = Json(await Tool(turn, "issue", new { recipient = member.Actor, id = "preserved", revision = 1,
                        program = new { kind = "Stop", vehicle = member.Vehicle } }));
                    Check.That(issue.GetProperty("ok").GetBoolean(), "A valid prepared request remains available after repairable errors.");
                    return "{\"reason\":\"PRIVATE_REASON готов\"}";
                }
                using var input = JsonDocument.Parse(turn.Text);
                string update = input.RootElement.GetProperty("update").GetString()!;
                long revision = input.RootElement.GetProperty("briefing").GetProperty("result")
                    .GetProperty("preparationRevision").GetInt64();
                var requests = Json(await Tool(turn, "prepared_requests", new { }));
                corrected = update.Contains("ready({})", StringComparison.Ordinal) &&
                    update.Contains(revision.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) &&
                    input.RootElement.GetProperty("briefing").GetProperty("result").GetProperty("preparedRequests").GetProperty("initialCount").GetInt32() == 1 &&
                    requests.GetProperty("result").GetProperty("items").EnumerateArray().Select(a => a.GetProperty("request")).Any(a =>
                        a.GetProperty("operatorOrder").ValueKind == JsonValueKind.Object &&
                        a.GetProperty("operatorOrder").GetProperty("id").GetString() == "preserved");
            }
            await Tool(turn, "ready", new { });
            return "{\"reason\":\"PRIVATE_REASON готовность подтверждена\"}";
        }
        using var original = Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
        using var game = TerraGame.Connect(original, "", c => new Session(c, Decide), default, progress).GetAwaiter().GetResult();
        using var run = game.Episode;
        Check.That(rootTurns == 2 && corrected && helpAvailable && errorsAvailable && run.NowUs == 0 && run.CanSave,
            "An incomplete preparation turn gets actionable current-revision feedback, keeps prior requests and can confirm readiness without a limit.");
        Check.That(progress.Values.Any(p => p.Actor == root.Actor && p.ToolErrors == 64 && p.ToolCalls >= 65) &&
            progress.Values.Any(p => p.Actor == root.Actor && p.CompletedDecisions == 2),
            "Headless progress exposes actual processed reply/tool/error counts before model clocks start.");
        Check.That(progress.Values.Count(p => p.Actor == root.Actor && p.Phase == "Инструменты") <= 16 &&
            progress.Lines.All(line => !line.Contains("PRIVATE_REASON", StringComparison.Ordinal) && !line.Contains(root.Actor, StringComparison.Ordinal)),
            "Repeated tool failures produce numerical milestones, without a transcript or a line for every call.");
    }

    static void ConsolePrivacy()
    {
        List<string> lines = [];
        var output = new TerraHeadlessProgress(lines.Add, "own");
        output.Report(new("PRIVATE_PHASE", "PRIVATE_OTHER_ACTOR", "other", "PRIVATE_EFFORT", true,
            "PRIVATE_DETAIL", NowUs: 9_000_000, CompletedDecisions: 999));
        Check.That(lines.Count == 0, "Player-side headless progress cannot disclose opposing slots or their counters.");
        var own = new TerraProgress("PRIVATE_PHASE", "PRIVATE_ACTOR", "own", "PRIVATE_EFFORT", true,
            "PRIVATE_DETAIL", NowUs: 7_000_000, CompletedDecisions: 3, ToolCalls: 4, ToolErrors: 2, Deciding: true);
        output.Report(own);
        output.Report(own with { Detail = "PRIVATE_NEW_DETAIL" });
        Check.That(lines.Count == 1 && !lines[0].Contains("PRIVATE", StringComparison.Ordinal) &&
            lines[0].Contains("t=7", StringComparison.Ordinal) && lines[0].Contains("ответов 3", StringComparison.Ordinal),
            "Console output uses fixed labels and numbers, excludes private fields and suppresses duplicate states.");
        var counts = TerraWakeCounts.For(new(1, 0, 9, [
            new(1, "observation", "PRIVATE_SOURCE", "PRIVATE_EVENT", 1),
            new(1, "periodic-review", "PRIVATE_SOURCE", "PRIVATE_EVENT", 2),
            new(1, "operator-order-failed", "PRIVATE_SOURCE", "PRIVATE_EVENT", 3),
            new(1, "PRIVATE_KIND", "PRIVATE_SOURCE", "PRIVATE_EVENT", 4),
            new(1, "observation", "PRIVATE_SOURCE", "PRIVATE_EVENT", 5, Immediate: false) ]));
        output.Report(own with { Wakes = counts });
        Check.That(counts.Observations == 1 && counts.Timer == 1 && counts.Orders == 1 && counts.Other == 1 && counts.Summary == 1 &&
            lines.Count == 2 && !lines[^1].Contains("PRIVATE", StringComparison.Ordinal) &&
            lines[^1].Contains("наблюдения=1", StringComparison.Ordinal) && lines[^1].Contains("к обзору=1", StringComparison.Ordinal),
            "Numeric wake categories distinguish immediate causes from accumulated summaries without exposing event kinds, text or sources.");
    }
}
