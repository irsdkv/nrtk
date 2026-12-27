namespace Nrtk;

// One owner and one assigned vehicle for the episode. No references to mutable world state.
public sealed class Knowledge(string actor, string vehicle)
{
    private Telemetry? self;
    private long? selfReceivedUs;
    private Contact? contact;
    private long? contactReceivedUs;

    public bool Receive(Reading reading, long receivedUs)
    {
        if (reading.Self.Vehicle != vehicle || reading.Self.Sequence <= self?.Sequence)
            return false;

        self = reading.Self;
        selfReceivedUs = receivedUs;
        // A missed detection doesn't refresh or invalidate the last known position.
        if (reading.Contact is { } detection)
        {
            contact = detection;
            contactReceivedUs = receivedUs;
        }
        return true;
    }

    internal void Restore(ActorView view, long nowUs)
    {
        if (view.Actor != actor || view.NowUs != nowUs ||
            (view.Self == null) != (view.SelfReceivedUs == null) ||
            (view.Contact == null) != (view.ContactReceivedUs == null) ||
            view.Self is { } own && (own.Vehicle != vehicle || own.SampleUs > view.SelfReceivedUs || view.SelfReceivedUs > nowUs) ||
            view.Contact is { } mark && (mark.Source != vehicle || mark.SampleUs > view.ContactReceivedUs || view.ContactReceivedUs > nowUs))
            throw new InvalidDataException("Сведения не соответствуют оператору или времени записи.");
        self = view.Self;
        selfReceivedUs = view.SelfReceivedUs;
        contact = view.Contact;
        contactReceivedUs = view.ContactReceivedUs;
    }

    public ActorView View(long nowUs) => new(actor, nowUs, self, selfReceivedUs, contact, contactReceivedUs);
}
