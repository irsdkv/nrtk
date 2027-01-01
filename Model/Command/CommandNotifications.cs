namespace Nrtk;

public sealed partial class Episode
{
    private static bool SourceMatches(CommandSubscription subscription, string source) =>
        subscription.Source == null || subscription.Source == source;

    private static bool Inside(Point point, CommandSubscription subscription) =>
        subscription.Minimum is not { } min || subscription.Maximum is not { } max ||
        point.X >= min.X && point.X <= max.X && point.Y >= min.Y && point.Y <= max.Y;

    private static long Freshness(CommandIntel state, CommandReport report) => state.Subscriptions
        .Where(s => s.Kind == "freshness" && SourceMatches(s, report.Source) && s.FreshnessUs != null)
        .Select(s => s.FreshnessUs!.Value).DefaultIfEmpty(state.DefaultFreshnessUs).Min();

    private static bool IsStale(CommandIntel state, CommandReport report, long atUs) =>
        (report.Telemetry != null || report.Observation != null) && atUs - report.SampleUs >= Freshness(state, report);

    // Own flag cues have their own access-controlled history, but both
    // authorized copies describe one vehicle and one telemetry timeline.
    private static CommandReport? OtherTelemetry(CommandIntel state, CommandReport report) =>
        state.Latest.GetValueOrDefault((report.CarryingFlag == null ? "own-flag:" : "telemetry:") + report.Source);

    private static string FreshnessKey(CommandReport report) =>
        report.Telemetry != null ? "telemetry:" + report.Source : ReportKey(report);

    private static Observation[] Marks(ObservationSlice? slice) => slice == null ? [] :
        [.. slice.Observations.GroupBy(o => o.Measurement).Select(group => group
            .OrderByDescending(o => o.Area != null).ThenByDescending(o => o.Type != null).First())];

    private static bool SameMark(Observation left, Observation right) =>
        left.Channel == right.Channel && left.Part == right.Part && left.Environmental == right.Environmental &&
        left.Type == right.Type && left.Sector == right.Sector &&
        (left.Area == null && right.Area == null || left.Area is { } a && right.Area is { } b &&
            a.Estimate == b.Estimate && a.ErrorM == b.ErrorM && a.AltitudeM == b.AltitudeM);

    private static bool MarksChanged(Observation[] before, Observation[] after) => before.Length != after.Length ||
        before.Any(old => before.Count(o => SameMark(old, o)) != after.Count(o => SameMark(old, o))) ||
        after.Any(current => before.Count(o => SameMark(current, o)) != after.Count(o => SameMark(current, o)));

    private static bool RegionMembershipChanged(ObservationSlice? before, ObservationSlice after, CommandSubscription subscription)
    {
        static IEnumerable<(SensorChannel Channel, string? Type, string? Part, bool Environmental, int? Sector)> Features(
            ObservationSlice? slice, CommandSubscription region) => Marks(slice)
            .Where(o => o.Area is { } area && Inside(area.Estimate, region))
            .Select(o => (o.Channel, o.Type, o.Part, o.Environmental, o.Sector));
        var prior = Features(before, subscription).GroupBy(o => o).ToDictionary(g => g.Key, g => g.Count());
        var current = Features(after, subscription).GroupBy(o => o).ToDictionary(g => g.Key, g => g.Count());
        return prior.Count != current.Count || prior.Any(p => current.GetValueOrDefault(p.Key) != p.Value);
    }

    private static int RegionCount(CommandIntel state, CommandSubscription subscription, long atUs,
        string? replaceKey = null, CommandReport? replacement = null, string? forceFreshKey = null)
    {
        IEnumerable<CommandReport> reports = state.Latest.Where(pair => pair.Key != replaceKey).Select(pair => pair.Value);
        if (replacement != null) reports = reports.Append(replacement);
        return reports.Where(r => r.Observation != null && SourceMatches(subscription, r.Source) &&
                (ReportKey(r) == forceFreshKey || !IsStale(state, r, atUs)))
            .SelectMany(r => r.Observation!.Observations.Where(o => o.Area is { } area && Inside(area.Estimate, subscription))
                .Select(o => (r.Id, o.Measurement)).Concat(r.Observation.Observations.All(o => o.Area == null) &&
                    r.LastContact is { } retained && (ReportKey(r) == forceFreshKey || atUs - retained.SampleUs < Freshness(state, r)) && Inside(retained.Estimate, subscription)
                    ? [(r.Id, -1)] : [])).Distinct().Count();
    }

    private void Wake(string actor, string kind, string source, string detail, int position, bool mandatory = false,
        bool urgent = false)
    {
        if (Finished) return;
        var state = Intelligence(actor);
        if (state.EventTimeUs != NowUs)
        {
            state.EventTimeUs = NowUs;
            state.EventKeys.Clear();
        }
        if (!state.EventKeys.Add((kind, source, detail, mandatory ? position : 0))) return;
        if (mandatory) state.MandatoryRevision = checked(state.MandatoryRevision + 1);
        position = journal.For(actor).Count + 1;
        journal.Add(NowUs, "event:" + kind, source, detail, audience: actor);
        if (Actor(actor).Role is not (ActorRole.Commander or ActorRole.Leader)) return;
        var matches = state.Subscriptions.Where(s => (s.Kind == kind || s.Kind == "*") && SourceMatches(s, source)).ToArray();
        // Ordinary measurements and progress accumulate for the next review.
        // Explicit subscriptions can request finer immediate notification.
        if (!mandatory && matches.Length > 0 && matches.All(s => s.Mode == CommandNotificationMode.Journal)) return;
        bool routine = kind is "observation" or "freshness" or "ack" or "overflow" or "expired" or "interrupted" or
            "operator-order-admitted" or "operator-order-status" or "operator-order-report";
        bool immediate = mandatory || matches.Length == 0 && (urgent || !routine) ||
            matches.Any(s => s.Mode == CommandNotificationMode.Immediate);
        var wake = new CommandWake(NowUs, kind, source, detail, position, immediate, mandatory);
        state.Pending.Add(wake);
    }

    private void QueueCommandEntry(string actor, Entry entry)
    {
        bool mandatory = entry.Kind is "task" or "intervention" or "command-mission" or "command-parent";
        bool ordinary = entry.Kind is "assignment-notice" or "permission-notice" or "control-answer" or
            "stock-reply" or "ack" or "unconfirmed" or "action-refused" or "mail" or
            "operator-order-admitted" or "operator-order-status" or "operator-order-report" or "command-request" or "command-allocation" or
            "reinforcement-request" or "reinforcement-received" or "reinforcement-report" or "objective" or "command-organization-notice" or "report-response" or
            "command-reserve-result" or "command-detachment-close";
        bool localFailure = entry.Kind is "overflow" or "expired" or "interrupted" &&
            Actor(actor).Role is ActorRole.Commander or ActorRole.Leader;
        if (mandatory || ordinary || localFailure || Intelligence(actor).Subscriptions.Any(s => s.Kind == entry.Kind || s.Kind == "*"))
            Wake(actor, entry.Kind, entry.Source, entry.Detail, journal.For(actor).Count, mandatory);
    }

    private void ReportTransitions(string actor, CommandReport? previous, CommandReport current)
    {
        var state = Intelligence(actor);
        int position = journal.For(actor).Count;
        if (current.Fact is { } fact)
        {
            var stage = fact.OperatorOrder?.Stage ?? fact.OperatorStatus?.Stage;
            string kind = stage is OperatorOrderStage.Rejected or OperatorOrderStage.Impossible ? "operator-order-failed" : fact.Kind;
            Wake(actor, kind, current.Source, fact.Detail, position);
            return;
        }
        if (current.Observation is { } observation)
        {
            var beforeMarks = Marks(previous?.Observation);
            var afterMarks = Marks(observation);
            bool changed = MarksChanged(beforeMarks, afterMarks);
            bool subscribed = state.Subscriptions.Any(s => s.Kind is "observation" or "*" && SourceMatches(s, current.Source));
            if (changed || subscribed)
                Wake(actor, "observation", current.Source, changed
                    ? $"Изменились признаки или геометрия доступных отметок · {beforeMarks.Length} → {afterMarks.Length}"
                    : "Получено повторное подтверждение известных отметок", position);
            foreach (var subscription in state.Subscriptions.Where(s => s.Kind == "region" && SourceMatches(s, current.Source)))
            {
                int before = RegionCount(state, subscription, NowUs, ReportKey(current), previous);
                int after = RegionCount(state, subscription, NowUs);
                if (before != after || RegionMembershipChanged(previous?.Observation, observation, subscription))
                    Wake(actor, "region", current.Source, $"{subscription.Id} · изменился состав доступных отметок · {before} → {after}", position);
            }
        }
        if (current.Telemetry is { } telemetry)
        {
            if (FlagChanged(previous, current))
                Wake(actor, "flag-carrier", current.Source,
                    $"«{current.Source}» подтвердил: {(current.CarryingFlag == true ? "несёт флаг" : "больше не несёт флаг")} · измерено {current.SampleUs} мкс", position);
            var other = OtherTelemetry(state, current);
            if (other?.Sequence >= current.Sequence) return;
            var before = (other != null && (previous == null || other.Sequence > previous.Sequence) ? other : previous)?.Telemetry;
            if (before != null && (before.Drive != telemetry.Drive || before.Camera != telemetry.Camera ||
                before.Payload != telemetry.Payload))
            {
                // Preserve a formal loss/recovery fact separately from the
                // periodic snapshot, with the original measurement identity.
                PublishCommandReport(actor, new($"function:{current.Source}:{current.Sequence}", "function", current.Source,
                    current.Sequence, current.SampleUs, current.Receipts,
                    Fact: new("function", $"Ход {telemetry.Drive} · наблюдение {telemetry.Camera} · нагрузка {telemetry.Payload}")));
            }
            foreach (var subscription in state.Subscriptions.Where(s =>
                         s.Kind is "energy" or "charges" && s.Threshold != null && SourceMatches(s, current.Source)))
            {
                long value = subscription.Kind == "energy" ? telemetry.EnergyUj : telemetry.Charges;
                long? prior = before == null ? null : subscription.Kind == "energy" ? before.EnergyUj : before.Charges;
                if (prior is long old && (old > subscription.Threshold) != (value > subscription.Threshold))
                    Wake(actor, subscription.Kind, current.Source, $"{subscription.Id} · {prior} → {value}", position);
            }
        }
        string key = FreshnessKey(current);
        bool telemetryUpdate = current.Telemetry != null;
        bool stale = IsStale(state, current, NowUs);
        if (!stale && state.Stale.Remove(key))
            Wake(actor, "freshness", current.Source, telemetryUpdate ? "Снова получена свежая телеметрия" :
                "Снова получены свежие наблюдения", position, urgent: telemetryUpdate);
        else if (stale && state.Stale.Add(key))
            Wake(actor, "freshness", current.Source, telemetryUpdate ? "Полученная телеметрия уже устарела" :
                "Полученные наблюдения уже устарели", position, urgent: telemetryUpdate);
        if (current.LastContact is { } confirmed && NowUs - confirmed.SampleUs < Freshness(state, current) && state.Stale.Remove("contact:" + key))
            Wake(actor, "freshness", current.Source, "Получена новая свежая отметка после просрочки", position);
        foreach (var subscription in state.Subscriptions.Where(s => s.Kind == "periodic-data" && s.PeriodUs != null && SourceMatches(s, current.Source)))
        {
            string expected = "periodic-data:" + subscription.Id + ":" + key;
            if (NowUs - current.SampleUs < subscription.PeriodUs && state.Stale.Remove(expected))
                Wake(actor, "periodic-data", current.Source, subscription.Id + " · периодические данные восстановились", position);
        }
    }

    private void UpdateCommandIntelligence()
    {
        if (!Scenario.CommandModel || Finished) return;
        InitializeCommandIntelligence();
        foreach (var (actor, state) in commandIntelligence)
        {
            string? signature = KnownGoalSignature(actor);
            if (signature != state.GoalSignature)
            {
                state.GoalSignature = signature;
                journal.Add(NowUs, "objective", actor, "Изменился объявленный ход цели · " + signature, audience: actor);
            }
            if (state.NextReviewUs is long due && due <= NowUs && state.IntervalUs is long interval)
            {
                Wake(actor, "periodic-review", actor, "Наступил периодический обзор", journal.For(actor).Count);
                state.NextReviewUs = NowUs > long.MaxValue - interval ? null : NowUs + interval;
            }
            foreach (var (storedKey, report) in state.Latest)
            {
                if (report.Telemetry == null && report.Observation == null) continue;
                if (report.Telemetry != null && Scenario.Contest?.Kind == BattleKind.Flag && OtherTelemetry(state, report) is { } other &&
                    (other.Sequence > report.Sequence || other.Sequence == report.Sequence && report.CarryingFlag == null)) continue;
                string key = report.CarryingFlag == null ? storedKey : FreshnessKey(report);
                if (report.LastContact is { } contact && NowUs - contact.SampleUs >= Freshness(state, report) && state.Stale.Add("contact:" + key))
                {
                    Wake(actor, "freshness", report.Source, "Последняя известная отметка устарела", journal.For(actor).Count);
                    if (report.Receipts[^1].ReceivedUs - contact.SampleUs < Freshness(state, report))
                        foreach (var subscription in state.Subscriptions.Where(s => s.Kind == "region" && SourceMatches(s, report.Source)))
                            if (RegionCount(state, subscription, NowUs, forceFreshKey: key) > 0 && RegionCount(state, subscription, NowUs) == 0)
                                Wake(actor, "region", report.Source, subscription.Id + " · свежих отметок больше нет", journal.For(actor).Count);
                }
                if (IsStale(state, report, NowUs) && state.Stale.Add(key))
                {
                    Wake(actor, "freshness", report.Source, report.Telemetry != null ? "Телеметрия устарела, состояние машины не подтверждено" :
                        "Наблюдения устарели", journal.For(actor).Count, urgent: report.Telemetry != null);
                    foreach (var subscription in state.Subscriptions.Where(s => s.Kind == "region" && SourceMatches(s, report.Source)))
                    {
                        int before = RegionCount(state, subscription, NowUs, forceFreshKey: key);
                        int after = RegionCount(state, subscription, NowUs);
                        if (before > 0 && after == 0)
                            Wake(actor, "region", report.Source, subscription.Id + " · свежих отметок больше нет", journal.For(actor).Count);
                    }
                }
                foreach (var subscription in state.Subscriptions.Where(s => s.Kind == "periodic-data" && s.PeriodUs != null && SourceMatches(s, report.Source)))
                    if (NowUs - report.SampleUs >= subscription.PeriodUs && state.Stale.Add("periodic-data:" + subscription.Id + ":" + key))
                        Wake(actor, "periodic-data", report.Source, subscription.Id + " · очередные данные не получены в срок", journal.For(actor).Count);
            }
            foreach (var subscription in state.Subscriptions.Where(s => s.Kind == "time" && s.Threshold != null))
                if (Scenario.DurationUs - NowUs <= subscription.Threshold && state.Stale.Add("time:" + subscription.Id))
                    Wake(actor, "time", actor, subscription.Id + " · пересечена граница оставшегося времени", journal.For(actor).Count);
        }
    }

    private string? KnownGoalSignature(string actor)
    {
        if (ObjectiveAt(actor)?.Contest is not { } contest) return null;
        var progress = contest.Progress;
        long? captureStarted = progress.HeldUs > 0 ? NowUs - progress.HeldUs : null;
        return $"{contest.Kind}:{progress.Flag}:{progress.DroppedAt}:{captureStarted}";
    }

    private CommandIntelligenceState? CaptureCommandIntelligence()
    {
        if (!Scenario.CommandModel) return null;
        if (commandIntelligence.Values.Any(s => s.Window != null))
            throw new InvalidOperationException("Дождитесь завершения решений командиров.");
        return new([.. commandIntelligence.Select(pair => new CommandActorIntelligence(pair.Key,
            pair.Value.Cursor, pair.Value.Attempt, pair.Value.IntervalUs, pair.Value.NextReviewUs,
            [.. pair.Value.Subscriptions], [.. pair.Value.Pending], [.. pair.Value.Latest.Values], [.. pair.Value.Stale],
            pair.Value.MandatoryRevision, pair.Value.GoalSignature))]);
    }

    private void RestoreCommandIntelligence(CommandIntelligenceState? saved)
    {
        if (saved == null) return;
        if (!Scenario.CommandModel || saved.Actors == null || saved.Actors.Length != actors.Count ||
            saved.Actors.DistinctBy(s => s.Actor).Count() != saved.Actors.Length)
            throw new InvalidDataException("Состав личных журналов командиров не совпадает.");
        commandIntelligence.Clear();
        foreach (var item in saved.Actors)
        {
            if (!actors.ContainsKey(item.Actor) || item.Cursor < 0 || item.Attempt < 0 || item.MandatoryRevision < 0 || item.IntervalUs is <= 0 ||
                item.NextReviewUs < 0 || (item.IntervalUs == null) != (item.NextReviewUs == null) ||
                item.Pending == null || item.Latest == null || item.Stale == null ||
                item.Pending.Any(w => w.TimeUs < 0 || w.TimeUs > NowUs || w.Position < 0) ||
                item.Latest.Any(r => r.Receipts.IsDefaultOrEmpty || r.Receipts[^1].Actor != item.Actor ||
                    r.SampleUs < 0 || r.SampleUs > r.Receipts[0].ReceivedUs || r.Receipts[^1].ReceivedUs > NowUs))
                throw new InvalidDataException("Повреждены знания или настройки вызовов командира.");
            var state = Intelligence(item.Actor);
            if (CommandSubscriptionsProblem(item.Subscriptions) is { } problem) throw new InvalidDataException(problem);
            state.Subscriptions = [.. item.Subscriptions];
            state.Cursor = item.Cursor;
            state.Attempt = item.Attempt;
            state.MandatoryRevision = item.MandatoryRevision;
            state.GoalSignature = item.GoalSignature;
            state.IntervalUs = item.IntervalUs;
            state.NextReviewUs = item.NextReviewUs;
            state.Pending.AddRange(item.Pending);
            foreach (var report in item.Latest) state.Latest.Add(ReportKey(report), report);
            state.Stale.UnionWith(item.Stale);
        }
    }
}
