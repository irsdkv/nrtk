namespace Nrtk;

static class FlightChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var source = Scenario.Read<Catalog>(Read("catalog.json")).Builds.First(b => b.Id == scenario.Vehicles[0].BuildId);
        var terrain = new Terrain();
        var profile = FlightProfile.Heavy;
        BattleUnit Aircraft(int watts, long stock, FlightProfile? type = null)
        {
            var build = source with
            {
                Flight = type ?? profile, Launch = new(Vertical: true),
                Assembly = source.Assembly with { Battery = new(stock, watts) }
            };
            build.Validate();
            var unit = new BattleUnit(scenario.Actors[0], scenario.Vehicles[0], build, terrain, new Journal())
                { Position = new(22, 80, 5) };
            unit.Power = unit.Allocate();
            return unit;
        }
        Point target = new(115, 80);
        var small = Aircraft(100, 25_000_000, FlightProfile.Light);
        Flight.Enter(small, AirMode.Hover, default, target, 0);
        var hover = Flight.Propose(small, terrain, 1_000_000);
        long paid = small.Power.LimitInterval(hover.Path.IntervalUs, hover.Watts);
        Check.That(hover.Watts == 50 && paid == 500_000 && hover.Path.End == small.Position,
            "Loaded hovering consumes energy even while stationary.");
        small.Power.Consume(paid, hover.Watts);
        small.Power = small.Allocate();
        var sink = Flight.Propose(small, terrain, 500_000);
        Check.That(small.Equipment.EnergyUj == 0 && sink.Watts == 0 && sink.Path.End == new Transform3(22, 80, 3.25),
            "A shared cutoff must leave the unpowered remainder in vertical descent.");

        var wing = Aircraft(35, 35_000_000);
        Flight.Enter(wing, AirMode.Wing, new(4, 0, 0), target, 2);
        var glide = Flight.Propose(wing, terrain, 1_000_000);
        Check.That(glide.Watts == 35 && glide.Path.End.X == 27 && Math.Abs(glide.Path.End.Z - 3.65) < 1e-12 &&
            Flight.Ascend(wing, AirMode.Wing, 4, 2, 87.5) == (0, 87.5),
            "Low power forces a forward glide; reference power sustains level flight without climb.");
        wing.Power.Consume(1_000_000, glide.Watts);
        wing.Power = wing.Allocate();
        var passive = Flight.Propose(wing, terrain, 1_000_000);
        Check.That(passive.Watts == 0 && passive.Path.After == new Transform3(5, 0, -2.25),
            "An admitted wing keeps moving after power exhaustion.");

        var change = profile.ToWing! with { SupportWatts = new(170, 170) };
        var hybrid = Aircraft(190, 1_000_000_000, profile with { ToWing = change });
        Flight.Enter(hybrid, AirMode.Hover, default, target, 0);
        Command order = new(1, hybrid.Actor.Actor, hybrid.Actor.Vehicle, FunctionKind.Drive, target, 0, 1_000_000)
            { Flight = new(AirMode.Wing, 5, 0) };
        Check.That(Flight.Admit(hybrid, order, 0).Accepted, "The source provides transition energy.");
        void Fly(bool transmit)
        {
            hybrid.Power = hybrid.Allocate(transmit);
            var (path, draw) = Flight.Propose(hybrid, terrain, 1_000_000);
            hybrid.Power.Consume(path.IntervalUs, draw);
            hybrid.Position = path.End;
            hybrid.Velocity = path.After;
            Flight.Advance(hybrid, terrain);
        }
        Fly(false);
        double? progress = hybrid.Flight!.Progress;
        Fly(true);
        Check.That(progress == 20d / 360 && hybrid.Flight.Progress == progress && hybrid.Equipment.EnergyUj == 620_000_000,
            "A transmitter taking the entire surplus stalls the transition but support still costs power.");
        Fly(false);
        Check.That(hybrid.Flight.Progress == 2 * progress && !Flight.CanLand(hybrid, default, 0, true),
            "Progress resumes from the paid fraction and cannot count as landing.");
        Flight.Impact(hybrid, false);
        Check.That(hybrid.Flight == null, "A collision destroys the transition without promoting the target mode.");

        var touch = new Transform3(3.5, 0, -1);
        Check.That(Flight.CanLand(wing, touch, 0, true) && !Flight.CanLand(wing, touch with { Z = -2 }, 0, true),
            "Touchdown judges pre-impact sink speed, even without propulsion.");
        Flight.Touchdown(wing, touch);
        wing.Position = new(22, 80, 0);
        wing.Velocity = touch with { Z = 0 };
        var roll = Flight.Propose(wing, terrain, 5_000_000);
        Check.That(wing.Flight!.Rolling && !wing.Flight.Landed && roll.Watts == 0 &&
            roll.Path.IntervalUs == 2_000_000 && roll.Path.End == new Transform3(25.5, 80, 0),
            "Wing touchdown starts a finite passive braking distance.");
        wing.Velocity = roll.Path.After;
        wing.Position = roll.Path.End;
        Flight.Advance(wing, terrain);
        Check.That(wing.Flight.Landed && !wing.Flight.Airborne && !wing.Flight.Rolling,
            "Only a stop on support completes the landing.");
    }
}
