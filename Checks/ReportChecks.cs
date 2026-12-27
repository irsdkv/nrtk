using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nrtk;

static class ReportChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("communications.json")) with
            { Mode = DecisionMode.Comparison, DurationUs = 18_000_000 };
        using var battle = Episode.Load(Read("catalog.json"), Scenario.Write(scenario));
        battle.Advance(5);
        var snapshot = battle.Snapshot();
        using var resumed = Episode.Resume(snapshot);
        resumed.RunToEnd();
        using var output = new MemoryStream();
        resumed.WriteReport(output);
        output.Position = 0;
        using var report = JsonDocument.Parse(output);
        var run = report.RootElement;
        var state = JsonNode.Parse(snapshot)!;
        Check.That(run.GetProperty("Mode").GetString() == "Comparison" &&
            run.GetProperty("ModelVersion").GetString() == state["ModelVersion"]!.GetValue<string>() &&
            run.GetProperty("GroupWaitSeconds").GetDouble() == DecisionCycle.Limit.TotalSeconds &&
            scenario.Actors.All(a => run.GetProperty("Programs").GetProperty(a.Actor).Deserialize<ProgramSpec>() == a.Program),
            "The continued report must identify the actual rules, decision mode, deadline and programs.");

        var events = run.GetProperty("Events");
        Check.That(events.GetArrayLength() == resumed.Events.Count &&
            run.GetProperty("Inboxes").GetProperty("Эхо").GetArrayLength() == 1,
            "Include even mail that arrived after the checkpoint.");
        foreach (var entry in resumed.Events.Where(e => e.Input != null))
        {
            var input = events[entry.Order - 1].GetProperty("Input");
            Check.That(!input.TryGetProperty("Inbox", out _) &&
                input.GetProperty("InboxCount").GetInt32() == entry.Input!.Inbox.Count,
                "Each decision must reference only the prefix available to this actor at that time.");
        }

        var side = scenario.Actors[0].Side;
        using var player = Episode.Load(Read("catalog.json"), Scenario.Write(scenario with { PlayerSide = side }));
        player.RunToEnd();
        output.SetLength(0);
        player.WriteReport(output);
        using var summary = JsonDocument.Parse(output.ToArray());
        Check.That(summary.RootElement.EnumerateObject().All(property =>
                property.Name is "NowUs" or "ModelVersion" or "Mode" or "GroupWaitSeconds" or "PlayerSide" or "Results") &&
            summary.RootElement.GetProperty("Results").EnumerateArray().Single().GetProperty("Side").GetString() == side,
            "A player report contains only public settings and the outcome for the chosen side.");

        using var compact = new MemoryStream();
        player.WriteSummary(compact);
        Check.That(compact.ToArray().SequenceEqual(output.ToArray()), "Both exports enforce the same player boundary.");

        // An intervention on a sealed page must survive the checkpoint without
        // duplicating counts or expanding the summary into all decision inputs.
        using var longRun = Episode.Load(Read("catalog.json"), Read("communications.json"));
        longRun.SetReceiveMail("Кадр", false);
        longRun.Advance(45);
        using var copy = Episode.Resume(longRun.Snapshot());
        copy.RunToEnd();
        compact.SetLength(0);
        copy.WriteSummary(compact);
        using var reduced = JsonDocument.Parse(compact.ToArray());
        var root = reduced.RootElement;
        var counts = root.GetProperty("EventCounts");
        Check.That(!root.TryGetProperty("Events", out _) && !root.TryGetProperty("Inboxes", out _) &&
            copy.Events.Count > Journal.Capacity && root.GetProperty("EventCount").GetInt32() == copy.Events.Count &&
            copy.Events.GroupBy(e => e.Kind).All(g => counts.GetProperty(g.Key).GetInt32() == g.Count()) &&
            root.GetProperty("Highlights").EnumerateArray().Any(h => h.GetProperty("Kind").GetString() == "intervention" &&
                copy.Events[h.GetProperty("Order").GetInt32() - 1].Kind == "intervention"),
            "Summarize the whole continued journal with exact one-based evidence links.");
        using var fresh = Episode.Load(root.GetProperty("Catalog").GetRawText(), root.GetProperty("Scenario").GetRawText());

        state["GroupWaitSeconds"] = 99;
        try
        {
            using var incompatible = Episode.Resume(state.ToJsonString());
            throw new Exception("Changing the deadline must not silently relabel a continuation.");
        }
        catch (InvalidDataException) { }
    }
}
