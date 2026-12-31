using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Nrtk;

public sealed record OperationFeedback(long TimeUs, string Kind, string Source, string Detail, long? CommandId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public TaskOrder? Task { get; init; }
}

public sealed partial record ActorView
{
    public ImmutableArray<OperationFeedback> Feedback { get; init; } = [];
}

public sealed partial class Episode
{
    // Scan only new rows of this actor's projected timeline. A missed call
    // keeps its unread slice. A retry already has the original frozen input.
    private sealed class FeedbackCursor(int offset)
    {
        public int Committed { get; private set; } = offset;
        private int through = offset;
        private ImmutableArray<OperationFeedback> pending = [];

        public ImmutableArray<OperationFeedback> Read(IReadOnlyList<Entry> events)
        {
            if ((uint)through > (uint)events.Count)
                throw new InvalidDataException("Позиция ответов выходит за пределы журнала актора.");
            ImmutableArray<OperationFeedback>.Builder? added = null;
            for (; through < events.Count; through++)
            {
                var e = events[through];
                if (e.Kind is "queued" or "sending" or "sent" or "interrupted" or "expired" or "overflow" or
                    "conflict" or "ack" or "unconfirmed" or "action-refused" or "compute-wait" or
                    "control-answer" or "board-reply" or "stock-reply")
                {
                    added ??= pending.ToBuilder();
                    added.Add(new(e.TimeUs, e.Kind, e.Source, e.Detail, e.CommandId) { Task = e.Task });
                }
            }
            if (added != null) pending = added.ToImmutable();
            return pending;
        }

        public void Commit()
        {
            Committed = through;
            pending = [];
        }
    }

    private readonly Dictionary<string, FeedbackCursor> feedback = [];

    // One slot pays for one call, even for an empty reply. The controller's
    // power demand is already part of the shared plan. No turn is spent while
    // offline. DecisionCycle still invokes and applies calls in scenario order.
    private List<ActorView> DecisionInputs()
    {
        List<ActorView> inputs = [];
        foreach (var actor in Scenario.Actors)
            if ((!actor.Local || actor.Human) && Ready(actor) && (!actor.Human || staff.CanDecide(actor.Actor)))
                inputs.Add(DecisionInput(actor.Actor));

        foreach (var unit in units)
        {
            var programs = unit.OnboardPrograms;
            if (programs.Length == 0 || unit.Unavailable(FunctionKind.Controller, unit.Power) != null) continue;
            int slots = Math.Min(unit.Build.ComputeSlots, programs.Length);
            for (int i = 0; i < programs.Length; i++)
            {
                string actor = programs[(unit.ComputeCursor + i) % programs.Length];
                if (i < slots) inputs.Add(DecisionInput(actor));
                else journal.Add(NowUs, "compute-wait", actor,
                    $"«{unit.Vehicle}» · лимит бортовых решений за интервал исчерпан, вызов отложен", audience: actor);
            }
            unit.ComputeCursor = (unit.ComputeCursor + slots) % programs.Length;
        }
        return inputs;
    }

    private ActorView DecisionInput(string actor)
    {
        if (!feedback.TryGetValue(actor, out var cursor)) feedback[actor] = cursor = new(0);
        var input = View(actor);
        var items = cursor.Read(EventsFor(actor));
        return items.IsEmpty ? input : input with { Feedback = items };
    }
}
