namespace Nrtk;

public sealed record CameraProfile(double RangeMeters, double Quality, double ErrorMeters, double NavigationErrorMeters)
{
    public void Validate()
    {
        if (!double.IsFinite(RangeMeters) || RangeMeters <= 0 ||
            !double.IsFinite(Quality) || Quality is < 0 or > 1 ||
            !double.IsFinite(ErrorMeters) || ErrorMeters <= 0 ||
            !double.IsFinite(NavigationErrorMeters) || NavigationErrorMeters <= 0)
            throw new ArgumentException("Дальность и радиусы ошибок должны быть положительными, качество камеры — от 0 до 1.");
    }
}

public static class Camera
{
    // One call per model second. Only a processed contact is exposed to the operator.
    public static Reading Sample(string vehicle, long sequence, long nowUs, Pose pose, Point target,
        CameraProfile profile, Equipment equipment, ActionResult? lastResult, Terrain ground, Random random)
    {
        // Equal-size vehicles in daylight. Only distance and opaque obstacles attenuate this profile.
        double raw = 0;
        if (equipment.TrySample() && ground.HasLineOfSight(pose.Position, target))
            raw = profile.Quality * Math.Max(0, 1 - pose.Position.DistanceTo(target) / profile.RangeMeters);

        Contact? contact = null;
        if (raw > 0 && random.NextDouble() < raw)
            contact = new Contact(vehicle, nowUs, Estimate(target, profile.ErrorMeters, random), profile.ErrorMeters);

        var navigation = pose with { Position = Estimate(pose.Position, profile.NavigationErrorMeters, random) };
        var self = new Telemetry(vehicle, sequence, nowUs, navigation, equipment.EnergyUj, equipment.Charges,
            equipment.Available(FunctionKind.Drive), equipment.Available(FunctionKind.Camera),
            equipment.Available(FunctionKind.Payload), lastResult, profile.NavigationErrorMeters);
        return new Reading(self, contact, raw);
    }

    private static Point Estimate(Point position, double errorMeters, Random random)
    {
        double angle = Math.Tau * random.NextDouble();
        double radius = errorMeters * Math.Sqrt(random.NextDouble());
        return new Point(position.X + radius * Math.Cos(angle), position.Y + radius * Math.Sin(angle));
    }
}
