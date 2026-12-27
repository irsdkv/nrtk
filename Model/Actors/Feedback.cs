using System.Collections.Immutable;

namespace Nrtk;

public sealed record OperationFeedback(long TimeUs, string Kind, string Source, string Detail, long? CommandId);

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
                if (e.Kind is "queued" or "sending" or "sent" or "expired" or "overflow" or "conflict" or
                    "ack" or "unconfirmed" or "action-refused" or "control-answer" or "board-reply" or "stock-reply")
                {
                    added ??= pending.ToBuilder();
                    added.Add(new(e.TimeUs, e.Kind, e.Source, e.Detail, e.CommandId));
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

    private ActorView DecisionInput(string actor)
    {
        if (!feedback.TryGetValue(actor, out var cursor)) feedback[actor] = cursor = new(0);
        var input = View(actor);
        var items = cursor.Read(EventsFor(actor));
        return items.IsEmpty ? input : input with { Feedback = items };
    }
}
