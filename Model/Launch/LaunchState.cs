using System.Text.Json.Serialization;

namespace Nrtk;

internal sealed record LaunchState
{
    public LaunchMount? Mount { get; set; }
    public FlightOrder? Order { get; set; }
    public Point Target { get; set; }
    public double Distance { get; set; }
    public double Speed { get; set; }
    public string? Outcome { get; set; }

    [JsonIgnore] public LaunchAction Action => Order?.Launch ?? LaunchAction.None;
    [JsonIgnore] public bool Runway => Action == LaunchAction.Runway || Mount == null && Speed > 0;
    [JsonIgnore] public bool Occupied => Mount != null || Order != null || Speed > 0;

    public void Interrupt()
    {
        if (Order != null || Speed > 0) Outcome = "Старт прерван препятствием";
        Order = null;
        Speed = 0;
        if (Mount == null) Distance = 0;
    }
}

internal sealed partial class BattleUnit
{
    public LaunchState Launch = new();

    // Rebound on placement and resume. Release changes the same mount state
    // used for motion and contact, without moving mass into the carrier design.
    public BattleUnit[] Riders = [];
    public double MountedKg => Riders.Length == 0 ? 0 : Riders.Sum(c => c.Launch.Mount == null ? 0 : c.Mass);

    public BattleUnit? FeedCarrier;

    public bool CradleReady(string id, PowerPlan? power = null)
    {
        power ??= Allocate();
        return Ready && Payload.Operational(Design.Root.Id) && Online(id, power) &&
            ControlProblem(Design.Get(id), power) == null;
    }

    // Proposal only. Controller events and resource cutoffs can shorten a span.
    public (double Distance, double Speed) LaunchStep;
    public long LiftUs;
}
