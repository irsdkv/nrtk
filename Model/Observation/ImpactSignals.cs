namespace Nrtk;

internal sealed partial class BattleUnit
{
    // Captures await the next paid sample of the same physical sensor.
    public readonly List<Signal> Impacts = [];

    public void DiscardInterruptedImpacts()
    {
        // Even a short loss of power or connection can end before the next sample.
        var power = Allocate();
        Impacts.RemoveAll(s => DeviceProblem(FunctionKind.Camera, power, s.Part) != null);
    }
}

public sealed partial class Episode
{
    private void ObserveImpact(Transform3 at, bool grounded, BattleUnit? source = null, string? part = null)
    {
        SensorPaths? paths = null;
        foreach (var u in units)
        foreach (var sensor in u.Build.Sensors)
        {
            if (sensor.Channel is not (SensorChannel.Sound or SensorChannel.Vibration) ||
                sensor.Channel == SensorChannel.Vibration && !grounded ||
                u.Build.SensorPart(sensor) is not { } id ||
                u.DeviceProblem(FunctionKind.Camera, u.Allocate(), id) != null) continue;

            paths ??= new(units, Obstacles());
            if (CaptureSignal(u, sensor, at, 1, "Удар", paths.Between(u, id, source, part),
                    environmental: true) is { } signal)
                u.Impacts.Add(signal);
        }
    }

    private void ObserveCollision(BattleUnit unit, Contacts.Hit hit)
    {
        bool grounded = hit.Key.Surface is "ground" or "rim" || GroundCoupled(unit, hit.Part.Id) ||
            hit.Other != null && GroundCoupled(hit.Other, hit.Key.OtherPart!);
        var point = new Transform3(hit.Point.X, hit.Point.Y, unit.World(hit.Part.Id).Z);
        ObserveImpact(point, grounded, unit, hit.Part.Id);
    }

    private void ObserveMaterialImpact(Transform3 at, string vehicle, string part)
    {
        var unit = Unit(vehicle);
        ObserveImpact(at, GroundCoupled(unit, part), unit, part);
    }
}
