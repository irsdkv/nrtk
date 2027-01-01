using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;

namespace Nrtk;

static class CommandIntelligenceChecks
{
    private sealed class Requester : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) => ValueTask.FromResult(
            new ProgramReply(call.Id.Cycle == 1 ? [new() { CommandReportRequest = new("Lt", "local-snapshot") }] : [],
                "Request known facts", call.Memory));
    }

    private sealed class GroveCommander : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) => ValueTask.FromResult(
            new ProgramReply(call.Id.Cycle == 1 ? [new() { OperatorOrder = new("Вектор", "grove-return", 1,
                new(OperatorProgramKind.Move, "Кедр") { Destination = new(185, 294), RadiusM = .5 }) }] : [],
                "Check ordinary Grove return channel", call.Memory));
    }
    private static Journal Journal(Episode battle) => (Journal)typeof(Episode)
        .GetField("journal", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(battle)!;

    private static JsonElement Tool(Episode battle, string actor, string name, CommandDecisionWindow? window = null)
    {
        var context = new TerraToolContext(battle, actor, battle.View(actor), false, [], decisionWindow: window);
        var result = new TerraToolCatalog().Invoke(context, name, JsonSerializer.SerializeToElement(new { }));
        return JsonSerializer.SerializeToElement(result, TerraToolJson.Options).GetProperty("result");
    }

    public static void Run()
    {
        HopDelivery();
        PagingAndWakes();
        MeasurementIdentity();
        RequestedReports();
        GroveReturn();
        NotificationHistory();
        ObservationTransitions();
        OwnFlagReports();
    }

    private static Episode Start(bool secondHopOutage = false, bool requestReports = false, bool flagReports = false)
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var setup = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = Scenario.Read<Catalog>(Read("catalog.json"));
        var first = setup.Actors[0] with { CanDrive = false, CanUsePayload = false, Superior = "Lt",
            Feeds = [new(setup.Actors[0].Vehicle, true, false)], Briefing = null, InitialTasks = [], Charter = "" };
        var lieutenant = first with { Actor = "Lt", Role = ActorRole.Leader, Superior = "HQ",
            Feeds = [new(first.Vehicle, false, false)], InitialInfo = "Observe and report known facts." };
        var commander = lieutenant with { Actor = "HQ", Role = ActorRole.Commander, Superior = null,
            Program = requestReports ? new("report-fixture", "1", External: true) : ProgramSpec.Reference };
        var second = setup.Actors[1] with { CanDrive = false, CanUsePayload = false, Briefing = null };
        var ready = setup with { Actors = [first, lieutenant, commander, second] };
        // ExplicitNetwork freezes distinct remote operator/Lt/HQ stations.
        ready = ready.ExplicitNetwork(catalog.Builds);
        string[] ids = ["sample", "first-hop", "second-hop", "enemy-sample", "report-request-hop"];
        var links = new[] {
            new TransportLink(ids[0], first.Vehicle, first.Actor, [ids[0]], 100_000, 100_000),
            new TransportLink(ids[1], first.Actor, lieutenant.Actor, [ids[1]], 100_000, 100_000),
            new TransportLink(ids[2], lieutenant.Actor, commander.Actor, [ids[2]], 100_000, 100_000),
            new TransportLink(ids[3], second.Vehicle, second.Actor, [ids[3]], 100_000, 100_000),
            new TransportLink(ids[4], commander.Actor, lieutenant.Actor, [ids[4]], 100_000, 100_000)
        };
        ready = ready with { CommandModel = true, DurationUs = 12_000_000, IntervalUs = 1_000_000,
            Contest = flagReports ? new(BattleKind.Flag) : ready.Contest,
            EndWhen = flagReports ? ready.Goals[0].Side : ready.EndWhen,
            Goals = flagReports ? [.. ready.Goals.Select((g, i) => g with
                { Center = new(40 + 40 * i, 80), RadiusM = 3, Function = FunctionKind.Drive })] : ready.Goals,
            Resources = [.. ids.Select(id => new TransportResource(id, 100_000))], Links = links,
            Outages = secondHopOutage ? [new("second-hop", 0, 4_000_000)] :
                requestReports ? [new("report-request-hop", 0, 4_000_000)] : [],
            Mail = ready.Mail with { LifetimeUs = 10_000_000 } };
        ready = CommandPreparation.Organize(ready, commander.Actor,
            [new(lieutenant, [first.Actor], [first.Vehicle], [], Terminal: lieutenant.Actor)]);
        var battle = Episode.Load(Scenario.Write(catalog), Scenario.Write(ready));
        if (requestReports) battle.Bind("HQ", new Requester());
        return battle;
    }

    private static void AdvanceTo(Episode battle, long timeUs)
    {
        int steps = 0;
        while (battle.NowUs < timeUs && !battle.Finished && steps++ < 1000) battle.Advance(.1);
        Check.That(battle.NowUs >= timeUs, "The fixture must reach its intended model-time boundary.");
    }

    private static void HopDelivery()
    {
        using var battle = Start(secondHopOutage: true);
        AdvanceTo(battle, 3_000_000);
        Check.That(battle.CommandSituationOf("Lt").Reports.Any(r => r.Report.Telemetry != null) &&
            battle.CommandSituationOf("HQ").Reports.All(r => r.Report.Telemetry == null),
            "Breaking the second real hop must leave the lieutenant informed and the HQ uninformed; no direct feed bypass.");
        AdvanceTo(battle, 5_000_000);
        var report = battle.CommandHistory("HQ", kind: "command-report").Items.Select(e => e.Report)
            .First(r => r?.Telemetry != null)!;
        Check.That(report.Receipts is [{ Actor: "Альфа" }, { Actor: "Lt" }, { Actor: "HQ", ReceivedUs: >= 4_000_000 }] &&
            report.Receipts[0].ReceivedUs < report.Receipts[1].ReceivedUs &&
            report.Receipts[1].ReceivedUs < report.Receipts[2].ReceivedUs &&
            report.SampleUs < report.Receipts[0].ReceivedUs,
            "Upward delivery preserves source measurement time and a later receipt on each actual transport hop.");
        Check.That(battle.CommandSituationOf("HQ", 3_000_000).Reports.All(r => r.Report.Telemetry == null) &&
            !Scenario.Write(battle.CommandSituationOf("HQ")).Contains("Вега", StringComparison.Ordinal),
            "A delayed old measurement appears in historical knowledge only after receipt and never reveals the enemy vehicle identity.");
    }

    private static void PagingAndWakes()
    {
        using var battle = Start();
        var log = Journal(battle);
        for (int i = 0; i < 6; i++) log.Add(0, "mail", "known", "row " + i, audience: "HQ");
        var first = battle.BeginCommandDecision("HQ");
        var filtered = battle.ReadCommandChanges("HQ", first.Attempt, limit: 1, source: "known");
        Check.That(filtered.Items.Length == 1, "A filtered page must still be bounded.");
        battle.CompleteCommandDecision("HQ", first.Attempt, true);
        var second = battle.BeginCommandDecision("HQ");
        Check.That(second.From == first.From, "A filtered read must not consume any unread events.");
        var partial = battle.ReadCommandChanges("HQ", second.Attempt, limit: 2);
        Check.That(partial.Next != null && !partial.Complete, "A partial diff advertises a continuation and frozen boundary.");
        battle.CompleteCommandDecision("HQ", second.Attempt, true);
        var third = battle.BeginCommandDecision("HQ");
        Check.That(third.From == partial.Next && third.Through == second.Through,
            "Successful partial reading advances only the contiguous served prefix.");
        battle.ReadCommandChanges("HQ", third.Attempt);
        battle.CompleteCommandDecision("HQ", third.Attempt, false);
        var retry = battle.BeginCommandDecision("HQ");
        Check.That(retry.From == third.From, "A failed attempt leaves the recipient cursor unchanged.");
        battle.ReadCommandChanges("HQ", retry.Attempt);
        log.Add(0, "intervention", "HQ", "new mandatory directive", audience: "HQ");
        battle.CompleteCommandDecision("HQ", retry.Attempt, true);
        Check.That(battle.PendingCommandWakes("HQ").Any(w => w.Mandatory && w.Position > retry.Through),
            "A mandatory instruction arriving during thought stays queued after the prior decision succeeds.");
        var before = battle.PendingCommandWakes("HQ");
        log.Add(0, "mail", "secret", "invisible", audience: "Бета");
        Check.That(battle.PendingCommandWakes("HQ").SequenceEqual(before),
            "An event addressed to the other side cannot wake the HQ or leave a timeline gap.");
        battle.SetCommandSubscriptions("HQ", [new("all", "*")]);
        var beforeOwnDecision = battle.PendingCommandWakes("HQ");
        log.Add(0, "decision", "HQ", "Own successful decision", audience: "HQ");
        Check.That(battle.PendingCommandWakes("HQ").SequenceEqual(beforeOwnDecision),
            "A wildcard subscription cannot turn recording the commander's own decision into a self-triggering call loop.");
        int beforeDirective = battle.EventsFor("HQ").Count;
        battle.SetDirective("HQ", new("Keep the reserve"));
        Check.That(battle.CommandSituationOf("HQ", 0, beforeDirective).Current?.Brief.Directive == null &&
            battle.CommandSituationOf("HQ", 0).Current?.Brief.Directive?.Text == "Keep the reserve",
            "Historical structural knowledge honors receipt order even for changes at equal model time.");
        using var resumed = Episode.Resume(battle.Snapshot());
        var resumedWindow = resumed.BeginCommandDecision("HQ");
        Check.That(resumedWindow.From == retry.Through && resumedWindow.Reasons.Any(w => w.Mandatory),
            "Saved cursors and mandatory wakes survive resume without acknowledging the new instruction.");
        resumed.CompleteCommandDecision("HQ", resumedWindow.Attempt, false);
    }

    private static void MeasurementIdentity()
    {
        using var battle = Start();
        var log = Journal(battle);
        var fresh = new Telemetry("Атлас", 20, 0, new(new(20, 80), 0), 100, 5, true, true, true, null);
        CommandReport Report(long sequence, Telemetry state) => new($"telemetry:Атлас:{sequence}", "telemetry", "Атлас",
            sequence, 0, [new("Альфа", 0), new("Lt", 0), new("HQ", 0)], state);
        log.Add(0, "command-report", "Атлас", "new", audience: "HQ", report: Report(20, fresh));
        log.Add(0, "command-report", "Атлас", "old", audience: "HQ", report: Report(19, fresh with { Sequence = 19, Drive = false }));
        var latest = battle.CommandSituationOf("HQ").Reports.Single(r => r.Report.Kind == "telemetry");
        Check.That(latest.Report.Sequence == 20 && latest.Report.Telemetry?.Drive == true &&
            battle.CommandHistory("HQ", kind: "command-report").Items.Count(e => e.Report?.Kind == "telemetry") == 2,
            "A late older report remains in history and cannot replace a newer functional state.");
        var wakes = battle.PendingCommandWakes("HQ");
        log.Add(0, "command-report", "Атлас", "duplicate", audience: "HQ", report: Report(20, fresh));
        Check.That(battle.PendingCommandWakes("HQ").SequenceEqual(wakes),
            "A second transport copy of one measurement neither confirms it independently nor adds a transition wake.");
        var failedDrive = fresh with { Sequence = 21, Drive = false };
        log.Add(0, "command-report", "Атлас", "received changed telemetry without a separate function packet",
            audience: "HQ", report: Report(21, failedDrive));
        Check.That(battle.PendingCommandWakes("HQ").Count(w => w.Kind == "function" && w.Source == "Атлас") == 1,
            "A real upstream telemetry change must notify the HQ even if its separate source function packet was lost.");
        log.Add(0, "command-report", "Атлас", "later duplicate function packet", audience: "HQ", report:
            new("function:Атлас:21", "function", "Атлас", 21, 0,
                [new("Альфа", 0), new("Lt", 0), new("HQ", 0)], Fact:
                new("function", "Ход False · наблюдение True · нагрузка True")));
        Check.That(battle.CommandHistory("HQ", kind: "event:function", source: "Атлас").Items.Length == 1,
            "The separate function packet and the received telemetry must share one measurement identity and one formal notification.");
        foreach (string original in new[] { "Альфа", "Lt" })
        {
            var receipts = original == "Lt" ? ImmutableArray.Create(new ReportReceipt("Lt", 0), new("HQ", 0)) :
                ImmutableArray.Create(new ReportReceipt("Альфа", 0), new("Lt", 0), new("HQ", 0));
            log.Add(0, "command-report", "same-author", "fact", audience: "HQ", report:
                new($"fact:{original}:7", "task", "same-author", 7, 0, receipts, Fact: new("task", original)));
        }
        Check.That(battle.CommandSituationOf("HQ").Reports.Count(r => r.Report.Kind == "task") == 2,
            "Facts from different original recipients with identical local positions and author remain distinct upstream.");
        foreach (int number in new[] { 1, 2 })
        {
            var order = new OperatorOrderRecord("Lt", new("Альфа", "typed-" + number, 1,
                new(OperatorProgramKind.Move, "Атлас") { Destination = new(20 + number, 80) }), number,
                0, OperatorOrderStage.Accepted, 0, "accepted", number);
            log.Add(0, "command-report", "Альфа", "typed", audience: "HQ", report:
                new("typed:" + number, "operator-order-status", "Альфа", number, 0,
                    [new("Альфа", 0), new("Lt", 0), new("HQ", 0)], Fact: new("operator-order-status", "accepted", OperatorOrder: order)));
        }
        Check.That(battle.CommandSituationOf("HQ").Reports.Where(r => r.Report.Fact?.OperatorOrder != null)
                .Select(r => r.Report.Fact!.OperatorOrder!.Order.Program?.Destination).Distinct().Count() == 2,
            "Distinct orders at one recipient retain their typed programs and parameters after upward delivery.");
        battle.SetCommandInterval("HQ", null);
        var window = battle.BeginCommandDecision("HQ");
        battle.ReadCommandChanges("HQ", window.Attempt);
        battle.CompleteCommandDecision("HQ", window.Attempt, true);
        AdvanceTo(battle, 3_000_000);
        int expired = battle.CommandHistory("HQ", kind: "event:freshness", source: "Атлас").Items.Length;
        AdvanceTo(battle, 3_500_000);
        Check.That(expired == 1 && battle.CommandHistory("HQ", kind: "event:freshness", source: "Атлас").Items.Length == 1 &&
            battle.PendingCommandWakes("HQ").Count(w => w.Kind == "freshness" && w.Source == "Атлас") == 1,
            "Loss of the last fresh telemetry triggers a single decision, never a repeated call as it ages.");
        var retained = new Contact("Атлас", 0, new(40, 80), 2);
        log.Add(battle.NowUs, "command-report", "Атлас", "fresh empty capture with old contact", audience: "HQ", report:
            new("observation:retained", "observation", "Атлас", 40, battle.NowUs,
                [new("Альфа", battle.NowUs), new("Lt", battle.NowUs), new("HQ", battle.NowUs)],
                Observation: new("Атлас", 40, battle.NowUs, []), LastContact: retained, LastContactReceivedUs: 0));
        var mark = battle.CommandSituationOf("HQ").Reports.Single(r => r.Report.Kind == "observation");
        Check.That(mark.Report.LastContact == retained && !mark.Stale && mark.ContactStale == true && mark.ContactAgeUs == battle.NowUs,
            "A fresh empty capture retains the old known contact without refreshing its position age or freshness.");
        battle.SetCommandSubscriptions("HQ", [new("fast", "freshness", FreshnessUs: 1_000_000)]);
        int oldPolicy = battle.EventsFor("HQ").Count;
        battle.SetCommandSubscriptions("HQ", [new("slow", "freshness", FreshnessUs: 10_000_000)]);
        Check.That(battle.CommandSituationOf("HQ", battle.NowUs, oldPolicy).Reports.Single(r => r.Report.Kind == "telemetry").Stale &&
            !battle.CommandSituationOf("HQ").Reports.Single(r => r.Report.Kind == "telemetry").Stale,
            "A historical query applies the source freshness policy known at its boundary, not a later subscription change.");
    }

    private static void RequestedReports()
    {
        using var battle = Start(requestReports: true);
        Check.That(typeof(Episode).GetMethod("SendCommandReportRequest", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(battle, ["Lt", new CommandReportRequest("HQ", "no-side-wide-import")]) is string,
            "A lieutenant cannot automatically import HQ knowledge by requesting a report outside its subordinate chain.");
        AdvanceTo(battle, 2_000_000);
        Check.That(battle.EventsFor("HQ").Any(e => e.Kind == "report-request") &&
            !battle.EventsFor("HQ").Any(e => e.Kind == "report-response") &&
            !battle.EventsFor("Lt").Any(e => e.Kind == "report-request-received"),
            "Requesting another actor's report cannot return an instant local lookup while the request link is down.");
        var links = Tool(battle, "HQ", "communications");
        var local = links.GetProperty("local");
        Check.That(local.GetProperty("queuedBytes").GetInt32() > 0 &&
            local.GetProperty("awaitingAck").EnumerateArray().Single().GetProperty("recipient").GetString() == "Lt" &&
            Tool(battle, "Lt", "communications").GetProperty("local").GetProperty("awaitingAck")
                .EnumerateArray().All(p => p.GetProperty("recipient").GetString() != "Lt") &&
            !links.GetProperty("streams").EnumerateArray().Any(s => s.GetProperty("source").GetString() == "Вега"),
            "A commander can diagnose its own queue and unconfirmed request without reading another station's waits or enemy feeds.");
        using var resumed = Episode.Resume(battle.Snapshot());
        resumed.Bind("HQ", new Requester());
        AdvanceTo(resumed, 6_000_000);
        var response = resumed.EventsFor("HQ").FirstOrDefault(e => e.Kind == "report-response");
        Check.That(response is { TimeUs: >= 4_000_000 } && response.Detail.Contains("local-snapshot", StringComparison.Ordinal) &&
            resumed.EventsFor("Lt").Count(e => e.Kind == "report-request-received") == 1 &&
            resumed.CommandHistory("HQ", kind: "command-report").Items.Where(e => e.TimeUs >= response.TimeUs)
                .All(e => e.Report!.SampleUs <= e.Report.Receipts[^2].ReceivedUs) &&
            !Scenario.Write(resumed.CommandSituationOf("HQ")).Contains("Вега", StringComparison.Ordinal),
            "A queued requested report survives resume, answers once using only previously received local facts, and travels back over the actual channel.");
    }

    private static void GroveReturn()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var plan = CommandScenarios.Prepare(PreparedBattles.Grove(Scenario.Read<Scenario>(Read("pass.json")), catalog, null), catalog);
        var lead = plan.Actors.Single(a => a.Actor == "Альфа");
        Check.That(lead.Feeds.Any(f => f.Source == "Кедр") && lead.Feeds.Any(f => f.Source == lead.Vehicle && f.Live) &&
            !lead.Feeds.Any(f => f.Source == "Искра"),
            "Removing the scripted lead overview keeps own and relief feeds without duplicating every subordinate stream.");
        plan = plan with { DurationUs = 180_000_000, Actors = [.. plan.Actors.Select(a => a.Actor == "Альфа"
            ? a with { Role = ActorRole.Commander, Program = new("grove-channel-fixture", "1", External: true),
                Feeds = [new(a.Vehicle, true, false)] } : a)] };
        plan = CommandPreparation.Organize(plan, "Альфа", []);
        using var battle = Episode.Load(Scenario.Write(catalog), Scenario.Write(plan));
        battle.Bind("Альфа", new GroveCommander());
        AdvanceTo(battle, 60_000_000);
        Check.That(battle.View("Вектор").OperatorOrders.Any(o => o.Order.Id == "grove-return" && o.Stage == OperatorOrderStage.Completed) &&
            battle.View("Альфа").OperatorReports.Any(r => r.Id == "grove-return" && r.Stage == OperatorOrderStage.Completed),
            "With ordinary Grove network bandwidth, autonomous generated reports must leave a real return path for an operator's completed order.");
        Check.That(!battle.View("Альфа").Peers.Any(p => p.State.Vehicle == "Кедр") &&
            battle.CommandSituationOf("Альфа").Reports.Any(r => r.Report.Telemetry?.Vehicle == "Кедр") &&
            battle.View("Альфа").CommandReports.Any(r => r.Fact?.OperatorOrder is { Stage: OperatorOrderStage.Completed } order &&
                order.Order.Id == "grove-return" && order.Order.Program?.Destination == new Point(185, 294)),
            "The Grove commander learns the subordinate machine through delivered upward reports, without a direct telemetry-feed bypass.");
        var completion = battle.EventsFor("Альфа").Where(e => e.Report?.Fact?.OperatorOrder is
            { Stage: OperatorOrderStage.Completed, Order.Id: "grove-return" }).ToArray();
        Check.That(completion.Length == 1 && completion[0].Report!.Receipts is [{ Actor: "Вектор" }, { Actor: "Альфа" }] &&
            battle.View("Альфа").OperatorReports.Any(r => r.Id == "grove-return" && r.Stage == OperatorOrderStage.Completed &&
                r.ReceivedUs == completion[0].TimeUs), "One delivered operator reply supplies both the typed order and the issuer's status.");
        battle.SetDirective("Альфа", new("Future directive at sixty seconds"));
        using var resumed = Episode.Resume(battle.Snapshot());
        Check.That(resumed.CommandSituationOf("Альфа", 0).Current is { SentOperatorOrders.Length: 0, OperatorReports.Length: 0, Brief.Directive: null } &&
            resumed.CommandSituationOf("Вектор", 0).Current?.OperatorOrders.Length == 0,
            "Restoring a later save cannot put future sent, admitted, confirmed orders or directives into the commander's initial historical view.");
        Check.That(resumed.CommandSituationOf("Альфа", 1_000_000).Current?.SentOperatorOrders.Any(o => o.Packet.Order.Id == "grove-return") == true,
            "Historical knowledge includes the actual pending send before any later receipt or structural update.");
    }

    private static void NotificationHistory()
    {
        using var battle = Start();
        long mandatory = battle.CommandMandatoryRevision("Lt");
        Journal(battle).Add(0, "task", "HQ", "accepted amendment", audience: "Lt");
        Journal(battle).Add(0, "task", "HQ", "accepted amendment", audience: "Lt");
        Check.That(battle.CommandMandatoryRevision("Lt") == mandatory + 2,
            "Distinct mandatory amendments at the same model instant must each invalidate a previously staged intention even when their display text matches.");
        Journal(battle).Add(0, "command-report", "Атлас", "retained contact", audience: "HQ", report:
            new("retained-region", "observation", "Атлас", 90, 0,
                [new("Альфа", 0), new("Lt", 0), new("HQ", 0)], Observation: new("Атлас", 90, 0, []),
                LastContact: new("Атлас", 0, new(40, 80), 2), LastContactReceivedUs: 0));
        battle.SetCommandSubscriptions("HQ", [
            new("age", "freshness", CommandNotificationMode.Journal, FreshnessUs: 1_000_000),
            new("box", "region", Minimum: new(0, 0), Maximum: new(100, 100))]);
        battle.SetCommandInterval("HQ", null);
        var window = battle.BeginCommandDecision("HQ");
        battle.ReadCommandChanges("HQ", window.Attempt);
        battle.CompleteCommandDecision("HQ", window.Attempt, true);
        AdvanceTo(battle, 1_000_000);
        Check.That(battle.PendingCommandWakes("HQ").Any(w => w.Kind == "region") &&
            !battle.PendingCommandWakes("HQ").Any(w => w.Kind == "freshness") &&
            battle.CommandHistory("HQ", kind: "event:freshness").Items.Length > 0 &&
            battle.CommandHistory("HQ", kind: "event:region").Items.Length == 1,
            "A retained contact becoming stale triggers one region transition, while journal-only freshness changes remain in the complete personal history without calling the commander.");
        AdvanceTo(battle, 1_500_000);
        Check.That(battle.CommandHistory("HQ", kind: "event:region").Items.Length == 1,
            "Increasing age after the crossing cannot repeat a formal region transition.");
    }

    private static void ObservationTransitions()
    {
        using var battle = Start();
        var log = Journal(battle);
        battle.SetCommandInterval("HQ", null);
        long sequence = 0;
        void Publish(Observation[] observations, string actor = "HQ")
        {
            long number = ++sequence;
            var slice = new ObservationSlice("stationary-fixture", number, battle.NowUs, [.. observations]);
            log.Add(battle.NowUs, "command-report", slice.Source, "visible measurement", audience: actor,
                report: new("stationary:" + number, "observation", slice.Source, number, battle.NowUs,
                    [new(actor, battle.NowUs)], Observation: slice));
        }
        Observation Mark(int number, double x) => new(SensorChannel.Visual, battle.NowUs, true, "vehicle",
            new("stationary-fixture", battle.NowUs, new(x, 80), 3), null, number);
        void Acknowledge()
        {
            var window = battle.BeginCommandDecision("HQ");
            battle.CompleteCommandDecision("HQ", window.Attempt, true, window.Reasons.Select(w => w.Position).Reverse().ToArray());
        }
        bool HasObservation()
        {
            var window = battle.BeginCommandDecision("HQ");
            bool found = window.Reasons.Any(w => w.Kind == "observation");
            battle.CompleteCommandDecision("HQ", window.Attempt, false);
            return found;
        }
        Acknowledge();
        Publish([Mark(1, 40)]);
        Check.That(HasObservation() && !battle.PendingCommandWakes("HQ").Any(w => w.Kind == "observation"),
            "The first visible mark must remain a pending summary under the ordinary observation policy.");
        Acknowledge();
        AdvanceTo(battle, 100_000);
        Publish([Mark(99, 42)]);
        Check.That(!battle.PendingCommandWakes("HQ").Any(w => w.Kind == "observation") &&
            battle.View("HQ").CommandReports.Single(r => r.Source == "stationary-fixture").SampleUs == battle.NowUs,
            "A newer timestamp, renumbered measurement and position inside the same uncertainty update the received data without a repeated default call.");
        var latest = battle.CommandSituationOf("HQ", battle.NowUs, includeCurrent: false);
        Check.That(latest.Current == null && latest.Reports.SequenceEqual(battle.CommandSituationOf("HQ", battle.NowUs).Reports),
            "Report-only freshness must match the frozen full situation while omitting its historical actor-view reconstruction.");
        AdvanceTo(battle, 200_000);
        Publish([Mark(3, 60)]);
        Check.That(HasObservation(), "Movement must remain a visible summary transition.");
        Acknowledge();
        AdvanceTo(battle, 300_000);
        Publish([]);
        Check.That(HasObservation(),
            "Disappearance of a mark must remain a formal transition.");
        Acknowledge();
        AdvanceTo(battle, 400_000);
        Publish([]);
        Check.That(!battle.PendingCommandWakes("HQ").Any(w => w.Kind == "observation"),
            "Repeated empty captures cannot recreate the already considered disappearance.");
        battle.SetCommandSubscriptions("HQ", [new("fine", "observation")]);
        AdvanceTo(battle, 500_000);
        Publish([]);
        Check.That(battle.PendingCommandWakes("HQ").Any(w => w.Kind == "observation") &&
            battle.CommandHistory("HQ", kind: "command-report", source: "stationary-fixture").Items.Length == 6,
            "An explicit fine observation policy may call on reconfirmation, and every original capture remains in full history.");
        battle.SetCommandSubscriptions("HQ", []);
        Acknowledge();
        Publish([Mark(1, 40)]);
        int beforeSmooth = battle.CommandHistory("HQ", kind: "event:observation", source: "stationary-fixture").Items.Length;
        for (int x = 42; x <= 60; x += 2)
        {
            AdvanceTo(battle, battle.NowUs + 100_000);
            Publish([Mark(1, x)]);
        }
        Check.That(battle.CommandHistory("HQ", kind: "event:observation", source: "stationary-fixture").Items.Length == beforeSmooth + 10 &&
            !battle.PendingCommandWakes("HQ").Any(w => w.Kind == "observation"),
            "Successive overlapping uncertain samples cannot hide smooth displacement; every visible geometry change remains selectable summary history.");
        battle.SetCommandSubscriptions("HQ", [new("box", "region", Source: "stationary-fixture",
            Minimum: new(0, 0), Maximum: new(50, 100))]);
        AdvanceTo(battle, battle.NowUs + 100_000);
        Publish([Mark(1, 40), Mark(2, 60)]);
        Acknowledge();
        int beforeRegion = battle.CommandHistory("HQ", kind: "event:region", source: "stationary-fixture").Items.Length;
        AdvanceTo(battle, battle.NowUs + 100_000);
        Publish([Mark(1, 40), Mark(2, 48)]);
        AdvanceTo(battle, battle.NowUs + 100_000);
        Publish([Mark(1, 40), Mark(2, 60)]);
        Check.That(battle.CommandHistory("HQ", kind: "event:region", source: "stationary-fixture").Items.Length == beforeRegion + 2 &&
            battle.PendingCommandWakes("HQ").Count(w => w.Kind == "region") == 2,
            "A known mark entering and leaving a nonempty region must preserve both 1→2 and 2→1 boundary transitions without hidden target identifiers.");
        battle.SetCommandSubscriptions("HQ", [new("quiet", "observation", CommandNotificationMode.Journal),
            new("box", "region", Source: "stationary-fixture", Minimum: new(0, 0), Maximum: new(50, 100))]);
        AdvanceTo(battle, battle.NowUs + 100_000);
        Publish([Mark(1, 40) with { Type = "carrier" }, Mark(2, 60) with { Type = "scout" }]);
        Acknowledge();
        int beforeSwap = battle.CommandHistory("HQ", kind: "event:region", source: "stationary-fixture").Items.Length;
        AdvanceTo(battle, battle.NowUs + 100_000);
        Publish([Mark(1, 60) with { Type = "carrier" }, Mark(2, 40) with { Type = "scout" }]);
        Check.That(battle.CommandHistory("HQ", kind: "event:region", source: "stationary-fixture").Items.Length == beforeSwap + 1 &&
            battle.PendingCommandWakes("HQ").Any(w => w.Kind == "region") &&
            !battle.PendingCommandWakes("HQ").Any(w => w.Kind == "observation"),
            "Distinguishable visible mark classes swapping across a region boundary must notify even at 1→1 with observation journaling; hidden identity is unnecessary.");
        int beforeFeatures = battle.CommandHistory("HQ", kind: "event:observation", source: "stationary-fixture").Items.Length;
        AdvanceTo(battle, battle.NowUs + 100_000);
        Publish([Mark(1, 60) with { Type = null, Area = null, Sector = 2 }, Mark(2, 40) with { Type = "scout" }]);
        AdvanceTo(battle, battle.NowUs + 100_000);
        Publish([Mark(1, 60) with { Type = "carrier" }, Mark(2, 40) with { Type = "scout" }]);
        Check.That(battle.CommandHistory("HQ", kind: "event:observation", source: "stationary-fixture").Items.Length == beforeFeatures + 2,
            "Loss and acquisition of classification, localization or bearing remain distinct formal transitions even with an unchanged mark count.");
        Publish([Mark(1, 40)], "Альфа");
        Check.That(!battle.PendingCommandWakes("Альфа").Any() &&
            battle.CommandHistory("Альфа", kind: "event:observation").Items.Length > 0,
            "A deterministic operator records and forwards its observation transition without accumulating an unused LLM wake queue.");
    }

    private static void OwnFlagReports()
    {
        // Fixed received samples isolate report permissions and transport. The
        // independent judge fixture supplies the physical incidental pickup.
        using var battle = Start(secondHopOutage: true, flagReports: true);
        var publish = typeof(Episode).GetMethod("PublishCommandTelemetry", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var carrying = new Telemetry("Атлас", 20_000, 0, new(new(40, 80), 0), 100, 5, true, true, true, null)
            { CarryingFlag = true };
        Journal(battle).Add(0, "command-report", "Атлас", "permitted generic feed arrived first", audience: "HQ", report:
            new("telemetry:Атлас:20000", "telemetry", "Атлас", 20_000, 0, [new("HQ", 0)], carrying.ForPeer()));
        publish.Invoke(battle, ["Альфа", carrying]);
        AdvanceTo(battle, 3_000_000);
        Check.That(battle.View("Lt").CommandReports.Single(r => r.Source == "Атлас" && r.Telemetry != null && r.CarryingFlag != null) is
            { CarryingFlag: true, Telemetry.CarryingFlag: false } &&
            !battle.View("HQ").CommandReports.Any(r => r.CarryingFlag == true),
            "An own sampled carrier cue survives the first real upward hop separately from scrubbed peer telemetry, without bypassing the second-hop outage.");
        AdvanceTo(battle, 5_000_000);
        var delivered = battle.View("HQ").CommandReports.Single(r => r.Source == "Атлас" && r.Telemetry != null && r.CarryingFlag != null);
        Check.That(delivered is { CarryingFlag: true, Telemetry.CarryingFlag: false } &&
            delivered.Receipts is [{ Actor: "Альфа" }, { Actor: "Lt" }, { Actor: "HQ", ReceivedUs: >= 4_000_000 }] &&
            battle.PendingCommandWakes("HQ").Any(w => w.Kind == "flag-carrier" && w.Source == "Атлас") &&
            battle.CommandSituationOf("HQ", 3_000_000).Reports.All(r => r.Report.CarryingFlag != true) &&
            !battle.View("Бета").CommandReports.Any(r => r.Source == "Атлас" && r.CarryingFlag != null),
            "Only the actual delayed HQ receipt identifies its own named carrier; the prior historical boundary and other side cannot see that cue.");
        var known = battle.CommandSituationOf("HQ").Reports.Single(r => r.Report.Id == delivered.Id && r.Report.CarryingFlag != null);
        Check.That(known.AgeUs == battle.NowUs && known.Stale && delivered.SampleUs == 0,
            "A delayed carrier report retains its original age and stale status rather than asserting a current moving carrier.");
        var dropped = carrying with { Sequence = 20_001, SampleUs = battle.NowUs, CarryingFlag = false };
        publish.Invoke(battle, ["Альфа", dropped]);
        Check.That(battle.View("HQ").CommandReports.Single(r => r.Source == "Атлас" && r.Telemetry != null && r.CarryingFlag != null).CarryingFlag == true,
            "A newly sampled loss cannot change remote HQ knowledge before delivery.");
        AdvanceTo(battle, 6_500_000);
        var afterDrop = battle.View("HQ").CommandReports.Single(r => r.Source == "Атлас" && r.Telemetry != null && r.CarryingFlag != null);
        Check.That(afterDrop is { CarryingFlag: false, Sequence: 20_001 } &&
            battle.CommandHistory("HQ", kind: "event:flag-carrier", source: "Атлас").Items.Length == 2,
            "The later negative own sample clears the named carrier and preserves both acquisition and loss transitions.");
        var window = battle.BeginCommandDecision("HQ");
        Journal(battle).Add(battle.NowUs, "command-report", "Атлас", "newer permitted generic peer sample", audience: "HQ", report:
            new("telemetry:Атлас:20002", "telemetry", "Атлас", 20_002, battle.NowUs, [new("HQ", battle.NowUs)],
                carrying.ForPeer() with { Sequence = 20_002, SampleUs = battle.NowUs }));
        Journal(battle).Add(battle.NowUs, "command-report", delivered.Source, "late old carrying sample", audience: "HQ", report: delivered);
        Check.That(battle.View("HQ").CommandReports.Single(r => r.Source == "Атлас" && r.Telemetry != null && r.CarryingFlag != null).CarryingFlag == false &&
            battle.CommandHistory("HQ", kind: "event:flag-carrier", source: "Атлас").Items.Length == 2 &&
            afterDrop != (afterDrop with { CarryingFlag = null }),
            "An old positive sample cannot replace a newer loss or add a duplicate wake; unknown and confirmed false have distinct value semantics.");
        var refresh = Tool(battle, "HQ", "briefing", window);
        var situation = refresh.GetProperty("situation");
        var card = situation.GetProperty("vehicles").EnumerateArray().Single(v => v.GetProperty("source").GetString() == "Атлас");
        Check.That(refresh.GetProperty("decision").GetProperty("through").GetInt32() == window.Through &&
            situation.GetProperty("through").GetInt32() > window.Through &&
            card.GetProperty("telemetry").GetProperty("evidence").GetProperty("sampleUs").GetInt64() == battle.NowUs &&
            !card.GetProperty("flag").GetProperty("carryingFlag").GetBoolean() &&
            card.GetProperty("flag").GetProperty("evidence").GetProperty("sampleUs").GetInt64() == dropped.SampleUs,
            "A refreshed briefing has one current vehicle card, independently aged flag evidence and an unchanged decision history boundary.");
        battle.CompleteCommandDecision("HQ", window.Attempt, false);
        AdvanceTo(battle, 7_000_000);
        using var resumed = Episode.Resume(battle.Snapshot());
        Check.That(resumed.View("HQ").CommandReports.SequenceEqual(battle.View("HQ").CommandReports) &&
            resumed.CommandSituationOf("HQ", 5_000_000).Reports.Any(r => r.Report.CarryingFlag == true) &&
            resumed.CommandSituationOf("HQ").Reports.Any(r => r.Report.CarryingFlag == false),
            "Saved and historical recipient knowledge preserves sampled carrier acquisition and the later loss.");
        AdvanceTo(resumed, 8_500_000);
        Check.That(!resumed.PendingCommandWakes("HQ").Any(w => w.Kind == "freshness" && w.Source == "Атлас" && w.TimeUs >= 8_000_000),
            "Expiry of an older flag cue does not report a telemetry outage while a newer authorized measurement is fresh.");
        resumed.SetCommandSubscriptions("HQ", [new("quiet", "freshness", CommandNotificationMode.Summary)]);
        AdvanceTo(resumed, 10_000_000);
        Check.That(resumed.EventsFor("HQ").Count(e => e.Kind == "event:freshness" && e.Source == "Атлас" && e.TimeUs >= 8_000_000) == 1 &&
            !resumed.PendingCommandWakes("HQ").Any(w => w.Kind == "freshness" && w.Source == "Атлас" && w.TimeUs >= 8_000_000),
            "One shared age transition honors an explicit summary-only subscription.");
        using var ordinary = Start();
        publish.Invoke(ordinary, ["Альфа", carrying]);
        Check.That(ordinary.View("Альфа").CommandReports.Single(r => r.Source == "Атлас" && r.Telemetry != null).CarryingFlag == null &&
            !carrying.ForPeer().CarryingFlag,
            "The report cue cannot invent flag access in another mode or weaken the ordinary peer telemetry filter.");
        var filter = typeof(Episode).GetMethod("Filter", BindingFlags.Instance | BindingFlags.NonPublic)!;
        string catalog = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json"));
        foreach (var role in new[] { ActorRole.Supply, ActorRole.Observer })
        {
            var plan = battle.Scenario with { Actors = [.. battle.Scenario.Actors.Select(a => a.Actor == "Альфа"
                ? a with { Role = role, TypedOrdersOnly = true } : a)] };
            using var converted = Episode.Load(catalog, Scenario.Write(plan));
            var own = (Telemetry)filter.Invoke(converted, ["Альфа", carrying])!;
            Check.That(own.CarryingFlag && !((Telemetry)filter.Invoke(converted, ["Бета", carrying])!).CarryingFlag &&
                !((Telemetry)filter.Invoke(converted, ["HQ", carrying])!).CarryingFlag &&
                !((Telemetry)filter.Invoke(converted, ["Lt", carrying])!).CarryingFlag,
                "A converted deterministic supply/observer operator may read only its own sampled cue; peer, HQ and leader bindings cannot acquire it.");
            publish.Invoke(converted, ["Альфа", own]);
            Check.That(converted.View("Альфа").CommandReports.Any(r => r.CarryingFlag == true),
                "A permitted converted support operator can report its own sampled carrier status through the same path.");
            using var unconverted = Episode.Load(catalog, Scenario.Write(plan with
                { Actors = [.. plan.Actors.Select(a => a.Actor == "Альфа" ? a with { TypedOrdersOnly = false } : a)] }));
            using var ordinaryMode = Episode.Load(catalog, Scenario.Write(plan with { CommandModel = false }));
            Check.That(!((Telemetry)filter.Invoke(unconverted, ["Альфа", carrying])!).CarryingFlag &&
                !((Telemetry)filter.Invoke(ordinaryMode, ["Альфа", carrying])!).CarryingFlag,
                "The own-cue extension applies only to converted command operators, preserving ordinary observer/supply filtering.");
            using var noAccess = Episode.Load(catalog, Scenario.Write(plan with { Actors = [.. plan.Actors.Select(a => a.Actor == "Альфа"
                ? a with { Feeds = [new("Атлас", false, false)] } : a)] }));
            noAccess.Advance(1);
            Check.That(noAccess.View("Альфа").Self == null && noAccess.View("Альфа").CommandReports.All(r => r.CarryingFlag == null),
                "An own binding and converted role do not create a telemetry feed or reveal a flag cue without actual source access.");
        }
    }
}
