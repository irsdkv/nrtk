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

    public ActorView View(long nowUs) => new(actor, nowUs, self, selfReceivedUs, contact, contactReceivedUs);
}
