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
        var source = scenario.Actors[1] with { Feeds = [], CanDrive = false, CanUsePayload = false, Local = true };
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

        // The first second has no route. The kit then spends one second on
        // the cable, followed by one on air. The return transmission is lost.
        var kit = build.StandaloneRelay(kit: true) with { Signature = new(RangeM: 12.5) };
        var peer = build.StandaloneRelay() with { Navigation = new(Band: 1) };
        var jammer = build.StandaloneSuppressor(new(1, 6, 1)) with { Assembly = block.Assembly };
        var watch = scanner with { Sensors = [new(SensorChannel.Radio, 1e6, 1, .1)] };
        var sender = source with { Actor = "sender", Vehicle = "hidden", Addresses = [new(operatorA.Actor)] };
        TerminalProfile Node(string id, ActorProfile a, string part = "radio") =>
            new(id, a.Vehicle, part, 8192, Addresses: [a.Vehicle, a.Actor]);
        var trial = scenario with
        {
            IntervalUs = 500_000, DurationUs = 6_000_000, Mail = new(MessageBytes: 512),
            Actors = [observer, sender, operatorA, operatorB],
            Vehicles = [
                new(observer.Vehicle, watch.Id, 1, new(new(20, 80), 0)),
                new(sender.Vehicle, kit.Id, 1, new(new(40, 80), 0)),
                new(operatorA.Vehicle, peer.Id, 1, new(new(32, 90), 0)),
                new(operatorB.Vehicle, jammer.Id, 1, new(new(27, 90), 0))],
            Goals = [scenario.Goals[0], scenario.Goals[1] with { Vehicles = [sender.Vehicle] }],
            Terminals = [
                Node("scan", observer), Node("bus", sender, "controller"),
                Node("peer", operatorA), Node("jam", operatorB),
                .. kit.RemoteNodes!.Parts.Select(id => new TerminalProfile(id, sender.Vehicle, id, 8192, true))],
            Resources = [new("channel", 512)],
            Links = [
                new("wire", "bus", "node-1", ["channel"], 512, 0, Line: "node-1"),
                new("air", "node-1", "peer", ["channel"], 512, 0),
                new("loss", "peer", "node-1", ["channel"], 64, 0, Success: 0),
                new("return", "node-1", "bus", ["channel"], 512, 0, Line: "node-1")]
        };
        var catalogText = Scenario.Write(new Catalog(2, [watch, kit, peer, jammer]));
        // An unrelated terminal cannot stand in for a silent vehicle's controller.
        foreach (var terminal in new TerminalProfile[]
        {
            new("spare", "", "", 8192, Addresses: [sender.Vehicle], Station: new(new(40, 80, 1), sender.Side, new())),
            new("spare", operatorA.Vehicle, "controller", 8192, Addresses: [sender.Vehicle])
        })
        {
            var wrong = trial with { Terminals = [.. trial.Terminals.Select(t =>
                t.Id == "bus" ? t with { Addresses = [sender.Actor] } : t), terminal] };
            try
            {
                Episode.Load(catalogText, Scenario.Write(wrong));
                throw new Exception("A vehicle address must require its own device.");
            }
            catch (InvalidDataException) { }
        }
        var exchange = Episode.Load(catalogText, Scenario.Write(trial));
        ActorView Scan() => exchange.View(observer.Actor);
        Check.That(exchange.SendMail(sender.Actor, operatorA.Actor, "private", confirm: true) != null &&
            exchange.View(operatorA.Actor).Self?.NavigationAvailable == true, "Link suppression leaves navigation available.");
        exchange.Advance(1);
        Check.That(Scan().Observations.Count == 0 && exchange.Machines[1].EnergyUj == kit.Assembly.Battery.CapacityUj,
            "Waiting for the suppressed destination creates no emission or transmission cost.");
        exchange.Advance(1);
        Check.That(Scan().Observations.Count == 0 && exchange.Machines[1].EnergyUj < kit.Assembly.Battery.CapacityUj,
            "The powered cable carries the message without a radio emission.");
        exchange.Advance(.5);
        var split = Episode.Resume(exchange.Snapshot());
        exchange.Advance(.5);
        string visible = Scenario.Write(Scan());
        Check.That(Scan().Observations is [{ Area.Estimate.X: > 37.89 and < 38.11, SampleUs: 2_000_000 }] &&
            !visible.Contains("private") && !visible.Contains("sender") && !visible.Contains("hidden") &&
            !visible.Contains("node-1") && exchange.View(operatorA.Actor).Inbox is [{ Text: "private" }],
            "Only the real recipient reads the content. The scanner sees the deployed antenna, not the carrier.");
        exchange.Advance(1);
        Check.That(Scan().Observations is [{ Area.Estimate.X: > 31 and < 32, SampleUs: 3_000_000 }],
            "The lost acknowledgement emits from the recipient.");
        exchange.RunToEnd();
        split.RunToEnd();
        Check.That(Scan().Observations is [{ Area.Estimate.X: > 37.89 and < 38.11, SampleUs: 5_000_000 }] &&
            exchange.View(operatorA.Actor).Inbox.Count == 1 && exchange.Snapshot() == split.Snapshot(),
            "The retry emits again, without duplicating delivery after a save mid-transmission.");
    }
}
