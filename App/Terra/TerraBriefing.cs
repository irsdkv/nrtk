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
            .Select(g => new { kind = g.Key, count = g.Count(), mandatory = g.Any(r => r.Mandatory), firstUs = g.Min(r => r.TimeUs), lastUs = g.Max(r => r.TimeUs) }),
        details = new { tool = "changes", view = "transitions" }
    };

    static object Situation(TerraToolContext c)
    {
        var v = c.View;
        var b = v.Brief;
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
            reports = c.Episode.CommandSituationOf(c.Actor, v.NowUs, c.DecisionWindow?.Through, includeCurrent: false).Reports.Select(Report),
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

    static object Report(KnownCommandReport k)
    {
        var r = k.Report;
        return new
        {
            r.Id, r.Kind, r.Source, r.Sequence, r.SampleUs, receivedUs = r.Receipts.LastOrDefault()?.ReceivedUs, k.AgeUs, k.Stale, r.CarryingFlag,
            telemetry = r.Telemetry is { } t ? new { t.Pose.Position, t.ErrorM, t.Drive, t.Camera, t.Payload, t.EnergyUj, t.Charges, t.NavigationAvailable } : null,
            observations = r.Observation?.Observations.Where(o => o.Area != null).Select(o => new { o.Measurement, o.SampleUs, o.Type, o.Area, o.Environmental }),
            retainedContact = r.Observation?.Observations.Any(o => o.Area != null) == true ? null : r.LastContact,
            k.ContactAgeUs, k.ContactStale,
            fact = r.Fact is { } fact ? new { fact.Kind, fact.Detail, fact.CommandId } : null,
            details = "situation/reports/event"
        };
    }
}
