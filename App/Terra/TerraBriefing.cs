namespace Nrtk;

// Received summaries keep the decision input small; full details remain queries.
internal static class TerraBriefing
{
    public static object Create(TerraToolContext c) => TerraToolJson.Success(new
    {
        actor = c.Actor, preparing = c.Preparing,
        winCondition = c.View.Objective is { Contest: not null } goal ? CommandScenarios.WinCondition(goal, c.Episode.Scenario.DurationUs) : null,
        preparationRevision = c.Preparation?.Revision(c.Actor), researchLimit = c.Preparation?.Scenario.CommandPreparationResearchCalls,
        instructions = c.Episode.PlayerInstructions(c.Actor),
        playerMessages = c.Episode.PlayerMessages(c.Actor).Where(m => m.State == PlayerMessageState.Pending && m.Kind != PlayerMessageKind.Instruction),
        cancelledInstructions = c.Episode.PlayerMessages(c.Actor).Where(m => m.State == PlayerMessageState.Cancelled).Select(m => new { m.Number, m.Revision, m.AnsweredUs }),
        playerRevision = c.Episode.PlayerMessageRevision(c.Actor), mandatoryRevision = c.Episode.CommandMandatoryRevision(c.Actor),
        decision = Decision(c.DecisionWindow), situation = Situation(c),
        preparedRequests = new { initialCount = c.PreparedRequests.Count, currentDecisionCount = c.StagedRequests.Count, tool = "prepared_requests", after = 0 },
        preparationMessages = c.Episode.Scenario.CommandPreparationMessages.Where(m => m.Recipient == c.Actor || m.Sender == c.Actor),
        reminder = "Можно решить сейчас по сводке. Краткие переходы: changes(view=transitions); полный журнал и детали необязательны. Подтверждается только выданный непрерывный префикс; остаток сохраняется. Отправка не означает исполнение."
    });

    static object? Decision(CommandDecisionWindow? w) => w == null ? null : new
    {
        w.Attempt, w.From, w.Through, reasonCount = w.Reasons.Length,
        mandatoryCount = w.Reasons.Count(r => r.Mandatory),
        latestMandatory = w.Reasons.Where(r => r.Mandatory).OrderByDescending(r => r.TimeUs).Take(8).Select(r => new { r.Kind, r.Source, r.TimeUs, r.Position }),
        reasons = w.Reasons.GroupBy(r => r.Kind).OrderByDescending(g => g.Any(r => r.Mandatory)).ThenByDescending(g => g.Max(r => r.TimeUs))
            .Select(g => new { kind = g.Key, count = g.Count(), mandatory = g.Any(r => r.Mandatory),
                sources = g.Select(r => r.Source).Distinct(), firstUs = g.Min(r => r.TimeUs), lastUs = g.Max(r => r.TimeUs) }),
        details = new { tool = "changes", view = "transitions" }
    };

    static object Situation(TerraToolContext c)
    {
        var v = c.View;
        var b = v.Brief;
        // An explicit refresh during a decision may see later receipts. The
        // separate changes window remains pinned until that decision ends.
        var known = c.Episode.CommandSituationOf(c.Actor, v.NowUs, includeCurrent: false);
        return new
        {
            v.Actor, v.NowUs, v.Map, v.Objective,
            brief = new
            {
                b.Role, b.Division, b.Superior, b.InitialInfo, b.CommandRevision, b.CommandActive,
                charter = new { text = b.Charter.Text == b.InitialInfo ? null : b.Charter.Text, sameAsInitialInfo = b.Charter.Text == b.InitialInfo, b.Charter.Author, b.Charter.Revision, b.Charter.ChangedUs },
                b.Directive, b.DirectiveRevision, tasks = b.Tasks.Where(t => t.State == TaskState.Active), knownTaskCount = b.Tasks.Length, details = "roster"
            },
            travelProfiles = v.TravelProfiles.Select(p => new { p.Vehicle, p.Mobile, p.InitialPosition, p.InitiallyDeployed }),
            known.Through,
            vehicles = Vehicles(known, v).Select(machine => machine.Card()),
            reports = known.Reports.Where(k => k.Report.Fact != null).Select(k => new
            {
                k.Report.Source, k.Report.Kind, evidence = Evidence(k), k.Report.Fact!.Detail, k.Report.Fact.CommandId
            }),
            orders = new
            {
                sent = v.SentOperatorOrders.GroupBy(s => (s.Packet.Order.Recipient, s.Packet.Order.Id)).Select(g => g.OrderByDescending(s => s.Packet.Order.Revision).ThenByDescending(s => s.Packet.Sequence).First())
                    .Select(s => new { s.Packet.Order.Recipient, s.Packet.Order.Id, s.Packet.Order.Revision, s.Packet.Order.Operation, program = s.Packet.Order.Program?.Kind, s.SentUs, s.MessageId }),
                confirmed = v.OperatorReports.GroupBy(r => (r.Recipient, r.Id)).Select(g => g.OrderByDescending(r => r.Revision).ThenByDescending(r => r.StatusVersion).ThenByDescending(r => r.ReceivedUs).First()),
                details = "orders"
            },
            organization = new { members = v.CommandOrganization.Members.Length, vehicles = v.CommandOrganization.Vehicles.Length, requests = v.CommandOrganization.Requests, details = "roster/resources/communications/unit/capabilities" }
        };
    }

    static object? Evidence(KnownCommandReport? k) => k == null ? null : new
    {
        k.Report.Id, k.Report.SampleUs, receivedUs = k.Report.Receipts[^1].ReceivedUs, k.AgeUs, k.Stale,
        via = k.Report.Receipts.Select(r => r.Actor)
    };

    internal sealed record Vehicle(string Source, KnownCommandReport? State, KnownCommandReport? Observation,
        KnownCommandReport? Flag)
    {
        public string Status => State == null ? "unknown" : State.Stale ? "stale" : "fresh";

        public object Card() => new
        {
            Source, Status,
            telemetry = State?.Report.Telemetry is { } t ? new
            {
                evidence = Evidence(State), t.Pose.Position, t.ErrorM, t.Drive, t.Camera, t.Payload,
                t.EnergyUj, t.Charges, t.NavigationAvailable
            } : null,
            flag = Flag == null ? null : new { Flag.Report.CarryingFlag, evidence = Evidence(Flag) },
            observation = Observation?.Report.Observation is { } slice ? new
            {
                evidence = Evidence(Observation), marks = slice.Observations,
                retainedContact = slice.Observations.Any(o => o.Area != null) ? null : Observation.Report.LastContact,
                Observation.ContactAgeUs, Observation.ContactStale
            } : null
        };

        public object Link() => new
        {
            Source, Status, telemetry = Evidence(State), observation = Evidence(Observation)
        };
    }

    internal static IEnumerable<Vehicle> Vehicles(CommandSituation known, ActorView? view)
    {
        var bySource = known.Reports.Where(k => k.Report.Telemetry != null || k.Report.Observation != null)
            .ToLookup(k => k.Report.Source);
        var deployed = view?.TravelProfiles.Where(p => p.InitiallyDeployed).Select(p => p.Vehicle) ?? [];
        foreach (string source in bySource.Select(g => g.Key).Union(deployed).Order(StringComparer.Ordinal))
        {
            var reports = bySource[source];
            var state = reports.Where(k => k.Report.Telemetry != null)
                .OrderByDescending(k => k.Report.Sequence).ThenBy(k => k.Report.Receipts[^1].ReceivedUs).FirstOrDefault();
            yield return new(source, state, reports.FirstOrDefault(k => k.Report.Observation != null),
                reports.FirstOrDefault(k => k.Report.CarryingFlag != null));
        }
    }
}
