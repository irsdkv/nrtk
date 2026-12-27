using System.Collections.Immutable;

namespace Nrtk;

public sealed partial record MessageContent(Command? Command = null, Reading? Reading = null,
    string? Text = null, Contact? Forwarded = null, long? Ack = null);

public sealed partial record DeliveryResult(ActionResult? Action = null);

public sealed record Message(long Id, string Sender, ImmutableArray<string> Recipients,
    long CreatedUs, long DeadlineUs, int Bytes, MessageContent Body, long? RetryUs = null,
    string? ReplaceKey = null)
{
    // Only the low word is a sender-visible sequence. The high word is private to the episode.
    public static long Number(long id) => id & uint.MaxValue;

    // ImmutableArray equality is by identity. The same recipients loaded from JSON have a new backing array.
    public bool Equals(Message? other) => other != null && Id == other.Id && Sender == other.Sender &&
        CreatedUs == other.CreatedUs && DeadlineUs == other.DeadlineUs && Bytes == other.Bytes &&
        RetryUs == other.RetryUs && ReplaceKey == other.ReplaceKey && Body == other.Body &&
        Recipients.SequenceEqual(other.Recipients);

    public override int GetHashCode() => Id.GetHashCode();
}

public sealed record MailProfile(int MessageBytes = 1024, long LifetimeUs = 10_000_000,
    long RetryUs = 2_000_000, int MaxPending = 8, int AckBytes = 64, long AckLifetimeUs = 10_000_000);
public sealed record MailGroup(string Name, string[] Members);
public sealed record MailAddress(string Address, bool CanSend = true)
{
    public bool Group { get; init; }
}

public sealed partial record ActorProfile
{
    public MailAddress[] Addresses { get; init; } = [];
    public bool ReceiveMail { get; init; } = true;
}

public sealed partial record Scenario
{
    public MailProfile Mail { get; init; } = new();
    public MailGroup[] Groups { get; init; } = [];
}
