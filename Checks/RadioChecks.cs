namespace Nrtk;

static class RadioChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var build = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1);
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var scanner = build.StandaloneSensor(SensorChannel.Radio) with
        {
            Navigation = new(Band: 1),
            Sensors = [new(SensorChannel.Radio, RangeM: 1e6, Quality: 1, BearingOnly: true)]
        };
        var beacon = build with { Sensors = [new(SensorChannel.Radar, RangeM: 1)] };
        var observer = scenario.Actors[0] with { CanDrive = false, CanUsePayload = false, Local = true };
        var source = scenario.Actors[1] with { CanDrive = false, CanUsePayload = false, Local = true };
        var operatorA = source with { Actor = "Пост А", Vehicle = "А" };
        var operatorB = source with { Actor = "Пост Б", Vehicle = "Б" };
        Episode Start(Build sensor, Build a, Build b)
        {
            var setup = scenario with
            {
                Seed = 2, IntervalUs = 500_000, DurationUs = 2_000_000,
                Actors = [observer, source, operatorA, operatorB],
                Vehicles = [
                    new(observer.Vehicle, sensor.Id, 1, new(new(20, 80), 0)),
                    new(source.Vehicle, beacon.Id, 1, new(new(40, 80), 0)),
                    new(operatorA.Vehicle, a.Id, 1, new(new(26, 90), 0)),
                    new(operatorB.Vehicle, b.Id, 1, new(new(26, 70), 0))],
                Goals = [scenario.Goals[0], scenario.Goals[1] with { Vehicles = [source.Vehicle] }]
            };
            return Episode.Load(Scenario.Write(new Catalog(2, [sensor, beacon, a, b])), Scenario.Write(setup));
        }

        var block = build.StandaloneSuppressor(new(1, 20, 1, Link: false, Navigation: true)) with
        {
            Assembly = build.Assembly with { Battery = new(8_000_000, 10), Charges = 0 }
        };
        var mismatch = build.StandaloneSuppressor(new(2, 20, 1, Scanner: true)) with { Id = "Второй" };
        var battle = Start(scanner, block, mismatch);
        var known = battle.View(observer.Actor);
        Check.That(known.Self is { NavigationAvailable: false, NavigationUs: null } &&
            known.Observations is [{ Channel: SensorChannel.Radio, Area: null, Sector: 0 }] &&
            known.Self.EnergyUj == scanner.Assembly.Battery.CapacityUj - scanner.Assembly.SampleUj &&
            battle.Machines[0].Pose.Position == new Point(20, 80),
            "Only the declared navigation source is blocked. Paid scanner reports a bearing, physical pose is unchanged.");
        battle.Advance(.5);
        var resumed = Episode.Resume(battle.Snapshot());
        battle.Advance(.5);
        resumed.Advance(.5);
        Check.That(battle.Machines[2].EnergyUj == 0 && battle.View(observer.Actor).Self?.NavigationUs == 1_000_000 &&
            battle.Snapshot() == resumed.Snapshot(),
            "Power exhaustion ends suppression at the same instant after resume.");

        Build Jam(double strength) => build.StandaloneSuppressor(new(1, 20, strength, Link: false, Scanner: true));
        var noScan = Start(scanner, Jam(1), mismatch).View(observer.Actor);
        var unpowered = Jam(1) with { Assembly = block.Assembly with { Battery = new(8_000_000, 7) } };
        var resistant = scanner with { Sensors = [scanner.Sensors[0] with { Resistance = .7 }] };
        var unpoweredSensor = scanner with
        {
            Assembly = scanner.Assembly with { Battery = new(scanner.Assembly.SampleUj - 1, 10) }
        };
        Check.That(noScan.Self is { NavigationAvailable: true } && noScan.Observations.Count == 0 &&
            Start(unpoweredSensor, unpowered, mismatch).View(observer.Actor).Observations.Count == 0 &&
            Start(scanner, unpowered, mismatch).View(observer.Actor).Observations.Count == 1 &&
            Start(resistant, Jam(.7), Jam(.6) with { Id = "Второй" }).View(observer.Actor).Observations.Count == 1,
            "Scanner-only loss requires power. Overlapping effects never add past the strongest compatible one.");
    }
}
