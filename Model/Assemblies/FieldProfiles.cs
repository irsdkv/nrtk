namespace Nrtk;

public static partial class FieldCatalog
{
    // The same load, motion, observation and energy rules run for a player edit and a preset.
    // These coefficients are game balance choices, independent of model names and country.
    public static Build Create(FieldPreset p)
    {
        bool mobile = p.SpeedMps > 0;
        bool relay = p.Kit is KitKind.Relay or KitKind.Carrier;
        var flight = Airframe(p);
        var effect = Effect(p.Kit);
        if (p.SingleUse)
            effect = effect with { Delivery = effect.Delivery with { Mode = DeliveryMode.SingleUse, ReachM = 2 } };
        bool hasPayload = p.Kit is KitKind.Direct or KitKind.Area or KitKind.Drop or KitKind.Engineer;
        if ((p.Channels.Length == 0) != (p.Kit == KitKind.Jammer) ||
            (p.Charges > 0) != hasPayload || p.Charges < 0 || p.SpeedMps < 0 || !double.IsFinite(p.SpeedMps) ||
            flight != null && !mobile || p.Minutes <= 0 || p.RangeM <= 0 || p.CapacityKg < 0 ||
            p.SingleUse && (p.Charges != 1 || p.Kit is not (KitKind.Direct or KitKind.Area)) ||
            p.CapacityKg == 0 && p.Kit is KitKind.Cargo or KitKind.Rescue or KitKind.Tow or KitKind.Carrier or KitKind.Drop)
            throw new ArgumentException($"Проверьте оснащение, ресурс и движение сборки «{p.Name}».");

        double speed = mobile ? p.SpeedMps : 1;
        double idle = 6 + Math.Sqrt(p.MassKg);
        double rolling = 4 + p.MassKg * (p.Frame == FrameKind.Tracks ? 1.4 : 1);
        double rated = flight == null ? 2 * (idle + rolling * speed) : 240 + (p.MassKg + p.CapacityKg) * 28;
        var drive = new DriveProfile(speed, p.Frame == FrameKind.Legs ? 2.2 : 1.45, idle, rated,
            rolling, rolling * .6, p.MassKg, .82, double.Hypot(p.LengthM, p.WidthM) / 2,
            speed * .8, rolling * 1.4, RoughSpeedFactor: p.Frame switch
            {
                FrameKind.Tracks => .7, FrameKind.Legs => .85, _ => .5
            }, MinRadiusM: mobile && p.Frame == FrameKind.Wheels ? p.LengthM : 0);
        int output = checked((int)Math.Ceiling(rated) + 100);
        var design = Assemble(p, output, effect.Delivery.Method, relay);
        var sensors = p.Channels.Select(channel => Sensor(channel, p.RadioFix)).ToArray();
        int sample = sensors.Sum(s => s.Active ? 6 : 1);
        double load = design.LoadKg / design.CapacityKg;
        // One sample per second. Reference duty is level travel, flight at the economical
        // reference point, or a stationary watch. Transmissions and shots cost extra.
        double towCost = design.Parts.Where(part => design.Towed(part.Id)).Sum(part => part.Profile.TowJoulesPerMeter);
        double travel = !mobile ? 0 : (flight?.Wing ?? flight?.Hover)?.Reference.Watts.At(load)
            ?? Math.Min(rated, idle + speed * (1 - .2 * load) * (rolling * (1 + .4 * load) + towCost));
        double watts = travel + sample + design.Parts.Sum(part => part.Profile.Power?.DemandWatts ?? 0);
        long energy = checked((long)Math.Ceiling(watts * p.Minutes * 60_000_000));
        return new(p.BuildId, p.Version,
            new(new(energy, output), relay ? 15 : 8, Math.Max(1, sample) * 1_000_000L, 12_000_000, p.Charges),
            drive, new(p.RangeM, .92, 1.5, .5), effect,
            new(relay ? 4096 : 1024, 64, 128, 200_000, 10_000_000, 8192), design)
        {
            Origin = new(p.SourceId, p.Original, p.Country, p.Name, p.Role, p.Basis, p.Version, p.Variant),
            Appearance = new(p.Frame, p.Kit, p.Count, p.Style),
            Flight = flight,
            Launch = flight == null ? null : new(Vertical: flight.Hover != null,
                Runway: flight.Wing == null ? null : new(100, 3, 1, speed), Guide: true, Release: true),
            // Legacy profiles require one channel even on a unit without a receiver.
            // A pure suppressor has no camera owner and cannot admit any readings.
            Sensors = sensors.Length != 0 ? sensors : [new(SensorChannel.Radio, Quality: 0)],
            Signature = new(RangeM: relay ? 2400 : 900)
        };
    }

    private static SensorProfile Sensor(SensorChannel channel, RadioFix fix) => channel switch
    {
        SensorChannel.Radio => new(channel, Automatic: new(Classify: .7, Locate: fix == RadioFix.None ? 0 : .8),
            BearingOnly: fix != RadioFix.Area, RadioFix: fix),
        SensorChannel.Sound or SensorChannel.Vibration => new(channel, Automatic: new(Classify: .5), BearingOnly: true),
        _ => new(channel, Automatic: new(Classify: .8))
    };

    private static EffectProfile Effect(KitKind kit) => kit switch
    {
        KitKind.Engineer => new(new("Расчистка", 30_000_000, 30_000_000, 1),
            new("Рабочий цикл", 1, 1), new(0, 0, WorkReachM: 4)),
        KitKind.Drop => new(new("Сброс", 3_000_000, 12_000_000, .75, DeliveryMode.Drop, ReleaseMount: "rack"),
            new("Сбрасываемый заряд", 16, .999), new(1, 0, 3, Material: MaterialClass.Fragment)),
        KitKind.Area => new(new("По площади", 2_000_000, 9_000_000, .7),
            new("Площадной заряд", 13, .999), new(1, 0, 5, Material: MaterialClass.Fragment)),
        KitKind.Direct => new(new("Точечная", 700_000, 4_000_000, .85),
            new("Точечный заряд", 11, .999), new(1, 0, Material: MaterialClass.Pulse)),
        // A dormant editable profile is required by Build even without a mounted payload.
        _ => new(new("Резерв", 1_000_000, 1_000_000, 0), new("Без нагрузки", 1, 1), new(1, 0))
    };

    private static FlightProfile? Airframe(FieldPreset p)
    {
        if (p.Frame is not (FrameKind.Copter or FrameKind.Helicopter or FrameKind.Wing or FrameKind.Vtol))
            return null;
        var profile = p.Frame == FrameKind.Vtol || p.Frame == FrameKind.Wing || p.MassKg >= 20
            ? FlightProfile.Heavy : FlightProfile.Light;
        double speed = p.SpeedMps;
        AirValue Speeds(double fraction) => new(speed * fraction, speed * fraction * .85);
        var hover = p.Frame == FrameKind.Wing ? null : profile.Hover! with
        {
            Fast = profile.Hover.Fast with { Speed = Speeds(p.Frame == FrameKind.Vtol ? .55 : 1) }
        };
        var wing = p.Frame is FrameKind.Wing or FrameKind.Vtol ? profile.Wing! with
        {
            Slow = profile.Wing.Slow! with { Speed = Speeds(.38) },
            Reference = profile.Wing.Reference with { Speed = Speeds(.66) },
            Fast = profile.Wing.Fast with { Speed = Speeds(1) },
            LandingMinMps = speed * .38, LandingMaxMps = speed * .75
        } : null;
        return profile with
        {
            Hover = hover, Wing = wing,
            ToWing = p.Frame == FrameKind.Vtol ? profile.ToWing : null,
            ToHover = p.Frame == FrameKind.Vtol ? profile.ToHover : null
        };
    }
}
