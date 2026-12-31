using System.Collections.Immutable;

namespace Nrtk;

public sealed record TerminalProfile(string Id, string Vehicle, string Part, int QueueBytes,
    bool Relay = false, string[]? Addresses = null, StationProfile? Station = null, int TransmitWatts = 2);
public sealed record StationProfile(Transform3 Position, string Side, SignatureProfile Signature,
    long EnergyUj = 1_000_000_000_000, bool Available = true);
public enum TerminalState { Ready, Offline, Destroyed }

public sealed partial record Scenario { public TerminalProfile[] Terminals { get; init; } = []; }

public sealed record RemoteCommand(string Part, bool Deploy);
public sealed partial record Request { public RemoteCommand? Remote { get; init; } }
public sealed partial record Command { public RemoteCommand? Remote { get; init; } }

public sealed record RemoteStatus(string Part, bool Stowed, bool Selected, bool Connected,
    TerminalState State, long RemainingUs);

public sealed partial record Telemetry
{
    public ImmutableArray<RemoteStatus> Nodes { get; init; } = [];

    public bool Equals(Telemetry? other) => other != null && Vehicle == other.Vehicle &&
        Sequence == other.Sequence && SampleUs == other.SampleUs && Pose == other.Pose &&
        EnergyUj == other.EnergyUj && Charges == other.Charges && Drive == other.Drive &&
        Camera == other.Camera && Payload == other.Payload && LastResult == other.LastResult &&
        ErrorM == other.ErrorM && HasBattery == other.HasBattery && HasPayload == other.HasPayload &&
        Guidance == other.Guidance && Ground == other.Ground && Flight == other.Flight && NavigationAvailable == other.NavigationAvailable &&
        NavigationUs == other.NavigationUs && AltitudeM == other.AltitudeM && Control == other.Control &&
        CarryingFlag == other.CarryingFlag && Nodes.SequenceEqual(other.Nodes) && Devices.SequenceEqual(other.Devices) &&
        Mechanisms.SequenceEqual(other.Mechanisms) && AttachedObjects.SequenceEqual(other.AttachedObjects) &&
        LastResultFunction == other.LastResultFunction && LastResultOperatorExecution == other.LastResultOperatorExecution &&
        LastResultExpired == other.LastResultExpired;

    public override int GetHashCode() => HashCode.Combine(Vehicle, Sequence, SampleUs);
}

internal readonly record struct RadioEndpoint(string Id, string Side, Transform3 Position,
    SignatureProfile Signature, BattleUnit? Unit, string Part);
