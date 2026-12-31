namespace Nrtk;

// Admission describes only the sender's handoff, never remote delivery or execution.
public sealed record MailSubmission(long? Number, bool Partial = false)
{
    public bool Accepted => Number != null;
}

// All evidence is local to the sender: its queue, a shared device or a returned ACK.
// A group result deliberately contains neither member names nor member counts.
public sealed record MailEvidence(bool Queued, bool Sending, bool DeliveredLocally, bool Acknowledged);

public sealed partial class Episode
{
    public MailSubmission SendPlayerMail(string sender, string address, string text,
        Contact? forwarded = null, bool confirm = false)
    {
        if (!actors.TryGetValue(sender, out var source) || Opponent(source)) return new(null);
        return SubmitManualMail(sender, address, text, forwarded, confirm);
    }

    private MailSubmission SubmitManualMail(string sender, string address, string text,
        Contact? forwarded, bool confirm)
    {
        EnsureBoundary();
        if (!actors.TryGetValue(sender, out var source) || !Ready(source)) return new(null);
        if (forwarded != null && !View(sender).Knows(forwarded)) return new(null);
        var result = delivery.SubmitMail(sender, address, text, forwarded, confirm);
        SettleManualAction(sender, result.Accepted);
        return result with { Number = result.Number is { } id ? Message.Number(id) : null };
    }

    public MailEvidence SenderMailEvidence(string sender, long number)
    {
        if (!actors.TryGetValue(sender, out var source) || Opponent(source)) return new(false, false, false, false);
        return delivery.SenderMailEvidence(sender, number);
    }
}
