using System.Text.Json.Serialization;

namespace Nrtk;

public sealed partial record Build
{
    public FlightProfile? Flight { get; init; }
}

public enum AirMode { Hover, Wing }
public sealed record FlightOrder(AirMode Mode, double Speed, double Climb, LaunchAction Launch = LaunchAction.None)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LaunchMount? ReceiveMount { get; init; }
}

// Interpolate each node at the current load before interpolating between speeds.
public sealed record AirValue(double Empty, double Full)
{
    public double At(double load) => Empty + (Full - Empty) * load;
}

public sealed record AirNode(AirValue Speed, AirValue Watts);
public sealed record AirTransition(AirValue SupportWatts, AirValue Joules, AirValue Seconds, AirValue SinkMps);
public sealed record AirBand(AirNode? Slow, AirNode Reference, AirNode Fast, AirValue SinkMps,
    double UpMps, double DownMps, double TurnRadPerSec, double MinRadiusM, double GlideRadPerSec,
    double LandingMinMps, double LandingMaxMps, double LandingDownMps)
{
    internal double Min(double q) => Slow?.Speed.At(q) ?? 0;

    internal void Validate(bool wing, double q)
    {
        double min = Min(q), cruise = Reference.Speed.At(q), fast = Fast.Speed.At(q);
        double watts = Reference.Watts.At(q);
        if (wing != (Slow != null) || (wing ? min <= 0 || min >= cruise : cruise != 0) || cruise >= fast ||
            watts <= 0 || Fast.Watts.At(q) < watts || Slow?.Watts.At(q) < watts ||
            SinkMps.At(q) <= 0 || UpMps <= 0 || DownMps <= 0 || TurnRadPerSec <= 0 ||
            MinRadiusM < 0 || GlideRadPerSec < 0 || LandingMinMps < 0 || LandingDownMps <= 0 ||
            Math.Max(min, LandingMinMps) > Math.Min(fast, LandingMaxMps) ||
            !double.IsFinite(min + cruise + fast + watts + Fast.Watts.At(q) + (Slow?.Watts.At(q) ?? 0) +
                SinkMps.At(q) + UpMps + DownMps + TurnRadPerSec + MinRadiusM + GlideRadPerSec +
                LandingMinMps + LandingMaxMps + LandingDownMps))
            throw new ArgumentException("Проверьте скорости, мощность и пределы посадки воздушного режима.");
    }

    // Start at the minimum-power node and approach the requested point only as far as paid.
    internal (double Speed, double Climb, double Draw) Limit(double q, double speed, double climb,
        double watts, double liftWattsPerMps)
    {
        double reference = Reference.Speed.At(q), minimum = Reference.Watts.At(q);
        if (watts < minimum)
            return (reference, -SinkMps.At(q) * (1 - watts / minimum), watts);
        var edge = speed < reference && Slow != null ? Slow : Fast;
        double span = edge.Speed.At(q) - reference;
        double extra = edge.Watts.At(q) - minimum;
        double fraction = Math.Clamp((speed - reference) / span, 0, 1);
        if (extra > 0) fraction = Math.Min(fraction, (watts - minimum) / extra);
        double horizontal = Math.Min(watts, minimum + fraction * extra);
        double vertical = Math.Min(Math.Clamp(climb, -DownMps, UpMps), (watts - horizontal) / liftWattsPerMps);
        return (reference + fraction * span, vertical, Math.Min(watts, horizontal + liftWattsPerMps * Math.Max(0, vertical)));
    }
}

// A transition accepts the whole source speed band and ends at the target's reference speed.
// MaxWatts comes from the installed drive, not a second power source.
public sealed record FlightProfile(AirBand? Hover, AirBand? Wing, AirTransition? ToWing,
    AirTransition? ToHover, AirValue RollMps2, double UpEfficiency, double MaxGrade, double CeilingM)
{
    public bool Supports(AirMode mode) => mode == AirMode.Hover ? Hover != null : mode == AirMode.Wing && Wing != null;
    internal AirBand Band(AirMode mode) => (mode == AirMode.Hover ? Hover : Wing)!;
    internal AirTransition? ChangeTo(AirMode mode) => mode == AirMode.Hover ? ToHover : ToWing;
    public double MinSpeed(AirMode mode, double load) => Band(mode).Min(load);

    public void Validate(double maxWatts)
    {
        if (Hover == null && Wing == null || UpEfficiency is not (> 0 and <= 1) || MaxGrade < 0 ||
            CeilingM <= 0 || !double.IsFinite(MaxGrade + CeilingM))
            throw new ArgumentException("Проверьте режимы полёта, КПД подъёма, потолок и уклон посадки.");
        foreach (double q in new[] { 0d, 1d })
        {
            Hover?.Validate(false, q);
            Wing?.Validate(true, q);
            if (RollMps2.At(q) <= 0 || !double.IsFinite(RollMps2.At(q)))
                throw new ArgumentException("Замедление пробега должно быть положительным.");
            foreach (var change in new[] { ToWing, ToHover })
            {
                if (change == null) continue;
                double hold = change.SupportWatts.At(q);
                if (Hover == null || Wing == null || hold >= maxWatts ||
                    hold < Math.Max(Hover.Fast.Watts.At(q), Math.Max(Wing.Fast.Watts.At(q), Wing.Slow!.Watts.At(q))) ||
                    change.Joules.At(q) <= 0 || change.Seconds.At(q) <= 0 || change.SinkMps.At(q) <= 0 ||
                    !double.IsFinite(hold + change.Joules.At(q) + change.Seconds.At(q) + change.SinkMps.At(q)))
                    throw new ArgumentException("Переход требует обоих режимов и запаса мощности для всего диапазона скоростей.");
            }
        }
    }

    // Fictional game profiles. Observation, payload effects and links are separate equipment.
    public static FlightProfile Light { get; } = new(
        new(null, new(new(0, 0), new(40, 60)), new(new(9, 7), new(90, 120)), new(3, 4),
            3, 2, 2, 0, 0, 0, 1, 1.5), null, null, null, new(2, 2), .85, .3, 50);

    public static FlightProfile Heavy { get; } = new(
        new(null, new(new(0, 0), new(90, 110)), new(new(6, 5), new(135, 160)), new(2.5, 3),
            2, 2, 1.6, 0, 0, 0, .8, 1.5),
        new(new(new(3, 3.5), new(125, 145)), new(new(5, 5), new(80, 95)),
            new(new(9, 8), new(140, 165)), new(2, 2.5), 2, 2, .7, 8, .25, 3, 6, 1.25),
        new(new(155, 180), new(320, 400), new(4, 5), new(3, 3.5)),
        new(new(155, 180), new(280, 360), new(3, 4), new(3, 3.5)),
        new(2, 1.5), .85, .2, 70);
}
