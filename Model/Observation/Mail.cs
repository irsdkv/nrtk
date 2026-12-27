using System.Collections.Immutable;

namespace Nrtk;

public sealed record AssignedTask(string Side, string Vehicle, Point Destination, bool Local, long MaxAgeUs);
public sealed record InboxItem(long Id, string Sender, long CreatedUs, long ReceivedUs, string? Text,
    Contact? Forwarded);

public sealed partial record ActorView
{
    public AssignedTask? Assignment { get; init; }
    public ImmutableArray<MailAddress> Addresses { get; init; } = [];
    public ImmutableList<InboxItem> Inbox { get; init; } = [];

    // A forwarded estimate must be one of the actor's actual reports, including its original error.
    public bool Knows(Contact contact) => contact == Contact || Observations.Any(o => o.Area == contact) ||
        Streams.Any(s => s.LastContact == contact || s.Slice.Observations.Any(o => o.Area == contact)) ||
        Inbox.Any(m => m.Forwarded == contact);
}

public sealed partial class Knowledge
{
    private readonly AssignedTask? assignment;
    private ImmutableList<InboxItem> inbox = [];

    // Delivery has checked the final recipient, permission and message ID. Store no group roster.
    internal void ReceiveMail(Message message, long nowUs)
    {
        inbox = inbox.Add(new(message.Id, message.Sender, message.CreatedUs, nowUs, message.Body.Text,
            message.Body.Forwarded));
    }

    private void RestoreMail(ActorView view, long nowUs)
    {
        if (view.Assignment != assignment || view.Inbox.Any(m =>
                m == null || m.Id <= 0 || string.IsNullOrWhiteSpace(m.Sender) || m.CreatedUs < 0 ||
                m.CreatedUs > m.ReceivedUs || m.ReceivedUs > nowUs ||
                string.IsNullOrWhiteSpace(m.Text) && m.Forwarded == null ||
                m.Forwarded is { } c && (c.SampleUs < 0 || c.SampleUs > m.CreatedUs || c.ErrorM <= 0)) ||
            view.Inbox.DistinctBy(m => m.Id).Count() != view.Inbox.Count)
            throw new InvalidDataException("Проверьте назначение и полученные сообщения актора.");
        inbox = view.Inbox;
    }
}
