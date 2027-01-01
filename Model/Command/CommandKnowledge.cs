using System.Collections.Immutable;

namespace Nrtk;

public enum CommandNotificationMode { Immediate, Summary, Journal }
public sealed record CommandSubscription(string Id, string Kind, CommandNotificationMode Mode = CommandNotificationMode.Immediate,
    string? Source = null, Point? Minimum = null, Point? Maximum = null,
    long? FreshnessUs = null, long? Threshold = null, long? PeriodUs = null);
public sealed record CommandWake(long TimeUs, string Kind, string Source, string Detail, int Position,
    bool Immediate = true, bool Mandatory = false);
public sealed record CommandDecisionWindow(long Attempt, int From, int Through, ImmutableArray<CommandWake> Reasons);
public sealed record CommandHistoryPage(ImmutableArray<Entry> Items, int After, int Through, int? Next, bool Complete);
public sealed record KnownCommandReport(CommandReport Report, long AgeUs, bool Stale,
    long? ContactAgeUs = null, bool? ContactStale = null);
public sealed record CommandSituation(string Actor, long AtUs, int Through,
    ImmutableArray<KnownCommandReport> Reports, ActorView? Current = null);
public sealed record CommandNotificationChange(ImmutableArray<CommandSubscription>? Subscriptions = null,
    long? IntervalUs = null, bool SetInterval = false)
{
    public bool Equals(CommandNotificationChange? other) => other != null && IntervalUs == other.IntervalUs &&
        SetInterval == other.SetInterval && (Subscriptions == null && other.Subscriptions == null ||
            Subscriptions is { } own && other.Subscriptions is { } theirs &&
            (own.IsDefault && theirs.IsDefault || !own.IsDefault && !theirs.IsDefault && own.SequenceEqual(theirs)));
    public override int GetHashCode() => HashCode.Combine(IntervalUs, SetInterval,
        Subscriptions is { IsDefault: false } subscriptions ? subscriptions.Length : 0);
}
public sealed record CommandDecisionCompletion(long Attempt, bool Success = true,
    long? PlayerRevision = null, long? MandatoryRevision = null, int[]? WakePositions = null)
{
    public bool Equals(CommandDecisionCompletion? other) => other != null && Attempt == other.Attempt && Success == other.Success &&
        PlayerRevision == other.PlayerRevision && MandatoryRevision == other.MandatoryRevision &&
        (WakePositions == other.WakePositions || WakePositions != null && other.WakePositions != null && WakePositions.SequenceEqual(other.WakePositions));
    public override int GetHashCode() => HashCode.Combine(Attempt, Success, PlayerRevision, MandatoryRevision, WakePositions?.Length);
}
public sealed partial record ActorAction
{
    public CommandNotificationChange? CommandNotifications { get; init; }
    public CommandDecisionCompletion? CommandDecisionCompleted { get; init; }
}

public sealed record CommandActorIntelligence(string Actor, int Cursor, long Attempt, long? IntervalUs,
    long? NextReviewUs, CommandSubscription[] Subscriptions, CommandWake[] Pending,
    CommandReport[] Latest, string[] Stale, long MandatoryRevision = 0, string? GoalSignature = null);
public sealed record CommandIntelligenceState(CommandActorIntelligence[] Actors);

public sealed partial record ActorView
{
    public ImmutableArray<CommandReport> CommandReports { get; init; } = [];
}

public sealed partial class Episode
{
    private sealed class CommandIntel
    {
        public int Cursor;
        public long Attempt;
        public long MandatoryRevision;
        public long? IntervalUs, NextReviewUs;
        public long DefaultFreshnessUs;
        public string? GoalSignature;
        public CommandSubscription[] Subscriptions = [];
        public readonly List<CommandWake> Pending = [];
        public readonly Dictionary<string, CommandReport> Latest = [];
        public readonly HashSet<string> Stale = [];
        public long EventTimeUs = -1;
        public readonly HashSet<(string Kind, string Source, string Detail, int MandatoryPosition)> EventKeys = [];
        public CommandDecisionWindow? Window;
        public readonly SortedDictionary<int, int> Served = [];
    }

    private readonly Dictionary<string, CommandIntel> commandIntelligence = [];
    private readonly Dictionary<string, ActorView> initialCommandKnowledge = [];
    private bool commandIntelligenceInitialized;

    private ActorView ProjectCommandIntelligence(ActorView view) => !Scenario.CommandModel ? view : view with
    {
        CommandReports = [.. Intelligence(view.Actor).Latest.Values.OrderBy(r => r.Kind, StringComparer.Ordinal)
            .ThenBy(r => r.Source, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal)]
    };

    private CommandIntel Intelligence(string actor)
    {
        if (!actors.ContainsKey(actor)) throw new ArgumentException("Неизвестный актор.");
        if (!commandIntelligence.TryGetValue(actor, out var state))
        {
            long? interval = actors[actor].Role switch
            {
                ActorRole.Commander => 120_000_000,
                ActorRole.Leader => 30_000_000,
                _ => null
            };
            commandIntelligence[actor] = state = new() { IntervalUs = interval,
                NextReviewUs = interval is long step ? NowUs + step : null,
                DefaultFreshnessUs = Math.Max(1, actors[actor].MaxAgeUs), GoalSignature = KnownGoalSignature(actor) };
        }
        return state;
    }

    private static string OrderKey(string recipient, string id) => "operator-order:" + Scenario.Write(new[] { recipient, id });

    private static string ReportKey(CommandReport report) => report.Fact?.OperatorOrder is { } order
        ? OrderKey(order.Order.Recipient, order.Order.Id)
        : report.Fact?.OperatorStatus is { } status
            ? "operator-status:" + Scenario.Write(new[] { status.Recipient, status.Id, report.Receipts[0].Actor })
            : report.Telemetry != null && report.CarryingFlag != null ? "own-flag:" + report.Source
            : report.Kind + ":" + report.Source +
              (report.Telemetry != null || report.Observation != null || report.Kind == "function" ? "" : ":" + report.Receipts[0].Actor);

    private void InitializeCommandIntelligence()
    {
        if (!Scenario.CommandModel || commandIntelligenceInitialized) return;
        commandIntelligenceInitialized = true;
        journal.Appended += ObserveCommandEntry;
        foreach (var actor in actors.Values)
        {
            Intelligence(actor.Actor);
            initialCommandKnowledge[actor.Actor] = View(actor.Actor);
        }
    }

    public ImmutableArray<CommandWake> PendingCommandWakes(string actor)
    {
        UpdateCommandIntelligence();
        return [.. Intelligence(actor).Pending.Where(w => w.Immediate)];
    }

    public bool CommandDecisionDue(string actor) => !Finished &&
        (Intelligence(actor).Attempt == 0 || !PendingCommandWakes(actor).IsEmpty);

    public long CommandMandatoryRevision(string actor) => Intelligence(actor).MandatoryRevision;

    public CommandDecisionWindow BeginCommandDecision(string actor)
    {
        UpdateCommandIntelligence();
        var state = Intelligence(actor);
        if (state.Window != null) throw new InvalidOperationException("Решение этого командира уже открыто.");
        int through = journal.For(actor).Count;
        if (state.Cursor > through) throw new InvalidDataException("Позиция командира вне его журнала.");
        state.Served.Clear();
        return state.Window = new(++state.Attempt, state.Cursor, through, [.. state.Pending]);
    }

    // Reads after the frozen boundary are explicit refreshes, never an implicit
    // expansion of an in-flight decision's acknowledgement range.
    public CommandHistoryPage ReadCommandChanges(string actor, long attempt, int? after = null, int limit = 128,
        string? kind = null, string? source = null, bool acknowledge = true)
    {
        var state = Intelligence(actor);
        var window = state.Window;
        if (window?.Attempt != attempt) throw new ArgumentException("Попытка решения закрыта или заменена.");
        int start = after ?? window.From;
        if (start < window.From || start > window.Through) throw new ArgumentOutOfRangeException(nameof(after));
        var page = ReadCommandHistory(actor, start, limit, window.Through, kind, source);
        // A filtered query says nothing about omitted rows. Only complete raw
        // pages can cover a segment of the recipient's contiguous prefix.
        if (acknowledge && kind == null && source == null)
            MarkCommandChangesRead(actor, attempt, start, page.Next ?? window.Through);
        return page;
    }

    // Presentation may reduce a raw page before exposing it. It confirms only
    // the complete summaries which fit the actual response, never unseen rows.
    public void MarkCommandChangesRead(string actor, long attempt, int after, int through)
    {
        var state = Intelligence(actor);
        if (state.Window is not { } window || window.Attempt != attempt ||
            after < window.From || through < after || through > window.Through)
            throw new ArgumentException("Проверьте попытку и выданный диапазон изменений.");
        state.Served[after] = Math.Max(state.Served.GetValueOrDefault(after), through);
    }

    public bool CompleteCommandDecision(string actor, long attempt, bool success, IReadOnlyCollection<int>? wakePositions = null)
    {
        var state = Intelligence(actor);
        if (state.Window is not { } window || window.Attempt != attempt) return false;
        if (success)
        {
            int end = state.Cursor;
            foreach (var (from, through) in state.Served)
                if (from <= end) end = Math.Max(end, through);
            state.Cursor = Math.Min(end, window.Through);
            // A mandatory update which arrived during thought remains queued.
            state.Pending.RemoveAll(w => window.Reasons.Contains(w) &&
                (w.Position <= state.Cursor || wakePositions?.Contains(w.Position) == true));
        }
        state.Window = null;
        state.Served.Clear();
        return true;
    }

    public CommandHistoryPage CommandHistory(string actor, int after = 0, int limit = 128,
        int? through = null, string? kind = null, string? source = null, long? atUs = null)
        => ReadCommandHistory(actor, after, limit, through ?? journal.For(actor).Count, kind, source, atUs);

    private CommandHistoryPage ReadCommandHistory(string actor, int after, int limit, int through,
        string? kind, string? source, long? atUs = null)
    {
        Intelligence(actor);
        var events = journal.For(actor);
        if (limit is < 1 or > 512 || after < 0 || through < after || through > events.Count || atUs < 0 || atUs > NowUs)
            throw new ArgumentOutOfRangeException(nameof(after), "Проверьте позицию, время и размер страницы (1–512).");
        if (atUs is long cutoff) through = ThroughAt(events, through, cutoff);
        if (after > through) throw new ArgumentOutOfRangeException(nameof(after), "Позиция ещё не была доступна в указанное время.");
        var rows = ImmutableArray.CreateBuilder<Entry>();
        int next = after;
        // A sparse filter still advances by bounded recipient-local segments.
        // Its continuation must not rescan the full remaining journal per call.
        while (next < through && rows.Count < limit && next - after < 512)
        {
            var entry = events[next++];
            if ((kind == null || entry.Kind == kind) && (source == null || entry.Source == source)) rows.Add(entry);
        }
        return new(rows.ToImmutable(), after, through, next < through ? next : null, next == through);
    }

    public CommandSituation CommandSituationOf(string actor, long? atUs = null, int? through = null,
        bool includeCurrent = true)
    {
        var state = Intelligence(actor);
        long at = atUs ?? NowUs;
        var events = journal.For(actor);
        int end = through ?? events.Count;
        if (at < 0 || at > NowUs || end < 0 || end > events.Count) throw new ArgumentOutOfRangeException(nameof(atUs));
        end = ThroughAt(events, end, at);
        IEnumerable<CommandReport> latest;
        if (at == NowUs && end == events.Count) latest = state.Latest.Values;
        else
        {
            var known = new Dictionary<string, CommandReport>();
            for (int i = 0; i < end; i++)
            {
                var entry = events[i];
                if (entry.TimeUs > at) break;
                if (entry.Report is not { } report) continue;
                string key = ReportKey(report);
                if (!known.TryGetValue(key, out var prior) || report.Sequence > prior.Sequence) known[key] = report;
            }
            latest = known.Values;
        }
        var reports = latest.OrderBy(r => r.Kind, StringComparer.Ordinal).ThenBy(r => r.Source, StringComparer.Ordinal).ToArray();
        var policy = state;
        if (at != NowUs || end != events.Count)
        {
            policy = new() { DefaultFreshnessUs = state.DefaultFreshnessUs };
            for (int i = 0; i < end; i++)
                if (events[i].Notifications?.Subscriptions is { } subscriptions) policy.Subscriptions = [.. subscriptions];
        }
        return new(actor, at, end, [.. reports.Select(r => new KnownCommandReport(r,
                at - r.SampleUs, IsStale(policy, r, at), r.LastContact == null ? null : at - r.LastContact.SampleUs,
                r.LastContact == null ? null : at - r.LastContact.SampleUs >= Freshness(policy, r)))], !includeCurrent ? null : atUs == null && through == null ? View(actor) :
            HistoricalCommandView(actor, at, end, reports));
    }

    private ActorView HistoricalCommandView(string actor, long atUs, int through, CommandReport[] reports)
    {
        var baseline = initialCommandKnowledge.GetValueOrDefault(actor) ?? new Knowledge(Actor(actor)).View(0);
        var events = journal.For(actor);
        for (int i = 0; i < through; i++)
            if (events[i] is { Kind: "command-knowledge", Input: { } input }) baseline = input;
        var self = baseline.Self;
        long? selfReceived = baseline.SelfReceivedUs;
        var peers = baseline.Peers;
        var streams = baseline.Streams;
        foreach (var report in reports.Where(r => r.Receipts[0].Actor == actor))
        {
            long received = report.Receipts[0].ReceivedUs;
            if (report.Telemetry is { } telemetry)
            {
                if (telemetry.Vehicle == Actor(actor).Vehicle)
                {
                    if (self == null || telemetry.Sequence >= self.Sequence) { self = telemetry; selfReceived = received; }
                }
                else
                {
                    var old = peers.FirstOrDefault(p => p.State.Vehicle == telemetry.Vehicle);
                    if (old != null && old.State.Sequence > telemetry.Sequence) continue;
                    var next = new PeerTelemetry(telemetry, received, telemetry.Control == null ? null : actor);
                    peers = old == null ? peers.Add(next) : peers.Replace(old, next);
                }
            }
            if (report.Observation is { } observation)
            {
                var old = streams.FirstOrDefault(s => s.Slice.Source == observation.Source);
                if (old != null && old.Slice.Sequence > observation.Sequence) continue;
                var contact = report.LastContact ?? Contact.LatestTarget(observation.Observations);
                var next = new ReceivedSlice(observation, received,
                    contact != null && (old?.LastContact == null || contact.SampleUs > old.LastContact.SampleUs) ? contact : old?.LastContact,
                    contact != null && (old?.LastContact == null || contact.SampleUs > old.LastContact.SampleUs)
                        ? report.LastContactReceivedUs ?? received : old?.ContactReceivedUs);
                streams = old == null ? streams.Add(next) : streams.Replace(old, next);
            }
        }
        var primary = streams.FirstOrDefault(s => s.Slice.Source == Actor(actor).Vehicle);
        var objective = baseline.Objective;
        if (objective?.Contest is { Progress.HeldUs: > 0 } contest)
            objective = objective with { Contest = contest with { Progress = contest.Progress with
                { HeldUs = contest.Progress.HeldUs + atUs - baseline.NowUs } } };
        return baseline with { NowUs = atUs, Self = self, SelfReceivedUs = selfReceived, Peers = peers,
            Streams = streams, Contact = primary?.LastContact, ContactReceivedUs = primary?.ContactReceivedUs,
            Objective = objective, Observations = primary == null ? [] : [.. primary.Slice.Observations], CommandReports = [.. reports] };
    }

    private static int ThroughAt(IReadOnlyList<Entry> events, int through, long timeUs)
    {
        int low = 0, high = through;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (events[middle].TimeUs <= timeUs) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    public void SetCommandInterval(string actor, long? intervalUs)
    {
        if (intervalUs is <= 0 || intervalUs > long.MaxValue - NowUs)
            throw new ArgumentOutOfRangeException(nameof(intervalUs));
        var state = Intelligence(actor);
        state.IntervalUs = intervalUs;
        state.NextReviewUs = intervalUs is long step ? NowUs + step : null;
        journal.Add(NowUs, "command-notifications", actor, "Изменён период обзора", audience: actor,
            notifications: new(IntervalUs: intervalUs, SetInterval: true));
    }

    public void SetCommandSubscriptions(string actor, CommandSubscription[] subscriptions)
    {
        if (CommandSubscriptionsProblem(subscriptions) is { } problem) throw new ArgumentException(problem);
        var state = Intelligence(actor);
        state.Subscriptions = [.. subscriptions];
        foreach (var (key, report) in state.Latest)
        {
            if (!IsStale(state, report, NowUs)) state.Stale.Remove(FreshnessKey(report));
            if (report.LastContact is { } contact && NowUs - contact.SampleUs < Freshness(state, report))
                state.Stale.Remove("contact:" + key);
        }
        journal.Add(NowUs, "command-notifications", actor, "Изменены подписки на события", audience: actor,
            notifications: new([.. subscriptions]));
    }

    public static string? CommandSubscriptionsProblem(CommandSubscription[]? subscriptions)
    {
        if (subscriptions == null || subscriptions.Any(s => s == null || string.IsNullOrWhiteSpace(s.Id) ||
            string.IsNullOrWhiteSpace(s.Kind) || !Enum.IsDefined(s.Mode) || s.FreshnessUs is <= 0 || s.PeriodUs is <= 0 ||
            (s.Minimum == null) != (s.Maximum == null) ||
            s.Minimum is { } min && s.Maximum is { } max && (!double.IsFinite(min.X) || !double.IsFinite(min.Y) ||
                !double.IsFinite(max.X) || !double.IsFinite(max.Y) || min.X > max.X || min.Y > max.Y)) ||
            subscriptions.DistinctBy(s => s.Id).Count() != subscriptions.Length)
            return "Проверьте идентификаторы, условия и область подписок.";
        return null;
    }

    private string? ApplyCommandNotifications(string actor, CommandNotificationChange change)
    {
        // Validate the entire change before applying either half.
        if (change.SetInterval && (change.IntervalUs is <= 0 || change.IntervalUs > long.MaxValue - NowUs))
            return "Интервал должен быть положительным; null отключает таймер";
        if (change.Subscriptions is { IsDefault: true }) return "Задайте массив подписок";
        try
        {
            if (change.Subscriptions is { } subscriptions) SetCommandSubscriptions(actor, [.. subscriptions]);
            if (change.SetInterval) SetCommandInterval(actor, change.IntervalUs);
            return null;
        }
        catch (ArgumentException ex) { return ex.Message; }
    }
}
