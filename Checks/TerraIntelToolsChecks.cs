using System.Reflection;
using System.Text;
using System.Text.Json;

namespace Nrtk;

static class TerraIntelToolsChecks
{
    sealed class DigestAcknowledgment(Episode run) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            if (!run.CommandDecisionDue(call.Id.Actor)) return ValueTask.FromResult(new ProgramReply([], "Already considered", call.Memory));
            var window = run.BeginCommandDecision(call.Id.Actor);
            return ValueTask.FromResult(new ProgramReply([new() { CommandDecisionCompleted = new(window.Attempt,
                WakePositions: window.Reasons.Select(w => w.Position).Reverse().ToArray()) }], "Considered digest", call.Memory));
        }
    }
    static Journal Journal(Episode episode) => (Journal)typeof(Episode)
        .GetField("journal", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(episode)!;
    static JsonElement Args(object value) => JsonSerializer.SerializeToElement(value, TerraToolJson.Options);
    static JsonElement Result(object value)
    {
        Check.That(JsonSerializer.SerializeToUtf8Bytes(value, TerraToolJson.Options).Length <= TerraIntelOutput.MaxBytes,
            "Every actual serialized history/detail tool result must fit the declared byte limit.");
        var json = Args(value);
        Check.That(json.GetProperty("ok").GetBoolean(), "The fixture tool call must succeed.");
        return json.GetProperty("result");
    }

    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var plan = Scenario.Read<Scenario>(Read("pass.json"));
        string actor = plan.Actors[0].Actor;
        plan = plan with { CommandModel = true, Actors = [.. plan.Actors.Select(a => a with
            { CanDrive = false, CanUsePayload = false, Role = a.Actor == actor ? ActorRole.Commander : a.Role })] };
        using var episode = Episode.Load(Read("catalog.json"), Scenario.Write(plan));
        var log = Journal(episode);
        string text = string.Concat(Enumerable.Repeat("Данные🙂", 900));
        var input = episode.View(actor) with { Brief = episode.View(actor).Brief with
            { Charter = new(text, TextAuthor.Player, 2, 0) } };
        for (int i = 0; i < 45; i++)
            log.Add(0, "fixture", actor, text + i, ((long)9 << 32) | (uint)(i + 1), actor, input,
                decision: new(i, 1, text, new ProgramReply([], "reason " + i, text)));
        log.Add(0, "command-report", plan.Actors[0].Vehicle, "received measurement", audience: actor,
            report: new("measurement", "telemetry", plan.Actors[0].Vehicle, 77, 0, [new(actor, 0)],
                new(plan.Actors[0].Vehicle, 77, 0, new(new(20, 80), 0), 11, 3, true, true, false, null), CarryingFlag: true));
        log.Add(0, "fixture", plan.Actors[1].Actor, "OTHER_SIDE_SECRET", audience: plan.Actors[1].Actor,
            input: episode.View(plan.Actors[1].Actor));
        var module = new TerraIntelTools();
        var window = episode.BeginCommandDecision(actor);
        TerraToolContext Context(CommandDecisionWindow current) => new(episode, actor, episode.View(actor), false, [], decisionWindow: current);
        object Invoke(CommandDecisionWindow current, string name, object args) => module.Invoke(Context(current), name, Args(args));
        var first = Result(Invoke(window, "changes", new { limit = 128 }));
        int next = first.GetProperty("next").GetInt32();
        Check.That(first.GetProperty("view").GetString() == "summary" && !first.GetProperty("complete").GetBoolean() &&
            next < window.Through && first.GetProperty("items").EnumerateArray().All(row =>
                row.GetProperty("unreadDetails").GetBoolean() && !row.TryGetProperty("input", out _)),
            "Large prior inputs and decisions must become explicit unread details; byte paging must stop before unexposed rows.");
        episode.CompleteCommandDecision(actor, window.Attempt, true);
        var remaining = episode.BeginCommandDecision(actor);
        Check.That(remaining.From == next, "Only complete summaries actually present in the byte-bounded response advance the cursor.");
        episode.CompleteCommandDecision(actor, remaining.Attempt, false);

        var filtered = episode.BeginCommandDecision(actor);
        Result(Invoke(filtered, "changes", new { limit = 128, kind = "fixture" }));
        episode.CompleteCommandDecision(actor, filtered.Attempt, true);
        var detailWindow = episode.BeginCommandDecision(actor);
        Check.That(detailWindow.From == filtered.From, "Filtered compact pages cannot acknowledge omitted events.");
        int position = first.GetProperty("items")[0].GetProperty("position").GetInt32();
        string Detail(string part)
        {
            var all = new StringBuilder();
            int offset = 0;
            while (true)
            {
                var page = Result(Invoke(detailWindow, "event", new { position, part, offset, limit = 4096 }));
                Check.That(!page.GetProperty("acknowledgesChanges").GetBoolean(), "Drilldown must declare that it does not acknowledge changes.");
                all.Append(page.GetProperty("text").GetString());
                if (page.GetProperty("complete").GetBoolean()) return all.ToString();
                int after = page.GetProperty("nextOffset").GetInt32();
                Check.That(after > offset, "Unicode detail pagination must always make progress.");
                offset = after;
            }
        }
        Check.That(Detail("detail") == text + "0", "Free-form Unicode text must be available exactly, without clipping or broken surrogate pairs.");
        using var record = JsonDocument.Parse(Detail("record"));
        Check.That(record.RootElement.GetProperty("input").GetProperty("brief").GetProperty("charter").GetProperty("text").GetString() == text &&
            record.RootElement.GetProperty("decision").GetProperty("memory").GetString() == text &&
            record.RootElement.GetProperty("commandId").GetInt64() == 1 && !record.RootElement.GetRawText().Contains("OTHER_SIDE_SECRET", StringComparison.Ordinal),
            "An exact actor-bound detail preserves its full snapshot/memory and sender-visible command number, without another side's data.");
        episode.CompleteCommandDecision(actor, detailWindow.Attempt, true);
        var allPages = episode.BeginCommandDecision(actor);
        Check.That(allPages.From == detailWindow.From, "Reading even the full original event must not advance the changes cursor.");
        var positions = new List<int>();
        bool measurement = false;
        int afterRow = allPages.From;
        while (true)
        {
            var page = Result(Invoke(allPages, "changes", new { after = afterRow, limit = 128 }));
            positions.AddRange(page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("position").GetInt32()));
            measurement |= page.GetProperty("items").EnumerateArray().Any(row => row.GetProperty("kind").GetString() == "command-report" &&
                row.GetProperty("sampleUs").GetInt64() == 0 && row.GetProperty("sequence").GetInt64() == 77 &&
                row.GetProperty("receivedUs").GetInt64() == 0 && row.GetProperty("receiptCount").GetInt32() == 1 &&
                row.GetProperty("carryingFlag").GetBoolean());
            if (page.GetProperty("complete").GetBoolean()) break;
            int following = page.GetProperty("next").GetInt32();
            Check.That(following > afterRow, "A compact history page must make forward progress.");
            afterRow = following;
        }
        Check.That(measurement && positions.SequenceEqual(Enumerable.Range(allPages.From + 1, allPages.Through - allPages.From)),
            "Byte continuation must expose every remaining local record exactly once, without hidden-world gaps.");
        episode.CompleteCommandDecision(actor, allPages.Attempt, true);
        var done = episode.BeginCommandDecision(actor);
        Check.That(done.From == allPages.Through, "Draining complete compact summaries acknowledges exactly their frozen upper boundary.");
        episode.CompleteCommandDecision(actor, done.Attempt, false);
        episode.SetCharter(actor, text);
        var situation = Result(Invoke(done, "situation", new { }));
        long atUs = situation.GetProperty("atUs").GetInt64();
        int through = situation.GetProperty("through").GetInt32();
        Check.That(situation.GetProperty("view").GetString() == "summary" && situation.GetProperty("unreadDetails").GetBoolean(),
            "Situation must distinguish its bounded preview from the original unread snapshot.");
        episode.SetCharter(actor, "AFTER_SNAPSHOT");
        var snapshotText = new StringBuilder();
        int snapshotOffset = 0;
        while (true)
        {
            var page = Result(Invoke(done, "situation", new { atUs, through, offset = snapshotOffset, limit = 4096 }));
            snapshotText.Append(page.GetProperty("text").GetString());
            if (page.GetProperty("complete").GetBoolean()) break;
            snapshotOffset = page.GetProperty("nextOffset").GetInt32();
        }
        using var snapshot = JsonDocument.Parse(snapshotText.ToString());
        Check.That(snapshot.RootElement.GetProperty("current").GetProperty("brief").GetProperty("charter").GetProperty("text").GetString() == text &&
            !snapshotText.ToString().Contains("AFTER_SNAPSHOT", StringComparison.Ordinal),
            "Situation detail pages must reconstruct the exact frozen recipient state despite later same-time changes.");
        for (int i = 0; i < 1000; i++) log.Add(0, "periodic-measurement", "sensor", "new capture", audience: actor);
        for (int i = 0; i < 1000; i++) log.Add(0, "event:periodic-review", actor, "review", audience: actor);
        log.Add(0, "event:observation", "sensor", "Mark appeared", audience: actor);
        log.Add(0, "event:observation", "sensor", "Mark disappeared", audience: actor);
        log.Add(0, "event:function", "sensor", "Drive lost", audience: actor);
        log.Add(0, "event:function", "sensor", "Drive restored", audience: actor);
        var unread = episode.BeginCommandDecision(actor);
        Check.That(unread.From == done.From, "Situation previews and detail chunks must not acknowledge unrelated changes.");
        var transitions = Result(Invoke(unread, "changes", new { view = "transitions" }));
        Check.That(!transitions.GetProperty("acknowledgesChanges").GetBoolean() && transitions.GetProperty("complete").GetBoolean() &&
            transitions.GetProperty("items").EnumerateArray().Any(row => row.GetProperty("kind").GetString() == "event:periodic-review" && row.GetProperty("count").GetInt32() == 1000) &&
            transitions.GetProperty("items").EnumerateArray().Where(row => row.GetProperty("kind").GetString() == "event:observation")
                .Select(row => row.GetProperty("detail").GetProperty("text").GetString()).SequenceEqual(["Mark appeared", "Mark disappeared"]) &&
            transitions.GetProperty("items").EnumerateArray().Where(row => row.GetProperty("kind").GetString() == "event:function")
                .Select(row => row.GetProperty("detail").GetProperty("text").GetString()).SequenceEqual(["Drive lost", "Drive restored"]),
            "One bounded digest skips raw captures and may coalesce repeated timers, but must retain a short appearance/disappearance and function loss/recovery in order without acknowledging measurements.");
        int[] presented = unread.Reasons.Select(r => r.Position).ToArray();
        episode.SetDirective(actor, new("NEWER_MANDATORY"));
        episode.CompleteCommandDecision(actor, unread.Attempt, true, presented);
        var newer = episode.BeginCommandDecision(actor);
        Check.That(newer.From == unread.From && newer.Reasons.Any(r => r.Mandatory) && newer.Reasons.All(r => !presented.Contains(r.Position)),
            "A successful digest-only decision clears presented causes but leaves unread history and a newer mandatory update intact.");
        episode.CompleteCommandDecision(actor, newer.Attempt, false, newer.Reasons.Select(r => r.Position).ToArray());
        Check.That(episode.CommandDecisionDue(actor), "A failed attempt cannot acknowledge presented causes.");
        var retry = episode.BeginCommandDecision(actor);
        episode.CompleteCommandDecision(actor, retry.Attempt, true, retry.Reasons.Select(r => r.Position).ToArray());
        Check.That(!episode.CommandDecisionDue(actor), "A no-op successful decision must not loop on already-presented causes when history stays unread.");
        var noOp = episode.BeginCommandDecision(actor);
        episode.CompleteCommandDecision(actor, noOp.Attempt, true, []);
        Check.That(!episode.CommandDecisionDue(actor), "Repeating an empty no-op cannot recreate an acknowledged wake.");
        CompletionDispatch(Read("catalog.json"), plan, actor);
    }

    static void CompletionDispatch(string catalog, Scenario plan, string actor)
    {
        plan = plan with { Actors = [.. plan.Actors.Select(a => a.Actor == actor
            ? a with { Program = new("digest-acknowledgment", "1", External: true) } : a)] };
        using var run = Episode.Load(catalog, Scenario.Write(plan));
        run.Bind(actor, new DigestAcknowledgment(run));
        run.SetCommandInterval(actor, null);
        Journal(run).Add(0, "mail", "fixture", "consider this notification", audience: actor);
        run.Advance(1);
        Check.That(!run.CommandDecisionDue(actor) && run.CanSave,
            "A real program reply must carry digest acknowledgment through the shared action dispatch, closing its window without repeated calls.");
        using var restored = Episode.Resume(run.Snapshot());
        var window = restored.BeginCommandDecision(actor);
        Check.That(window.From == 0 && !window.Reasons.Any(),
            "Applied digest acknowledgment survives save/load while the independently unread history cursor remains unchanged.");
        restored.CompleteCommandDecision(actor, window.Attempt, false);
    }
}
