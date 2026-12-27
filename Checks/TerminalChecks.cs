namespace Nrtk;

static class TerminalChecks
{
    public static void Run()
    {
        const long second = 1_000_000;
        string file = Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json");
        var first = Scenario.Read<Catalog>(File.ReadAllText(file)).Builds[0];
        CheckRadio(first);
        var build = first.StandaloneRelay(kit: true);
        var node = build.Design.Get("node-3");
        var spare = new StockItem("Запас", "Склад", "Узлы", StockKind.Module,
            Spare: new("Узел", WorkOrder.Model(build, node.Id), node.Profile.Resistance.Durability));
        Check.That(!WorkOrder.Accepts(build, node, WorkKind.Install, null, "kit") &&
            !WorkOrder.Accepts(build, node, WorkKind.Replace, spare, "kit"),
            "Workshop orders cannot convert a stowed relay into an installed module or replace it as one.");
        var bus = build.Design.Get("controller");
        build.Design.Parts[Array.IndexOf(build.Design.Parts, bus)] =
            bus with { Profile = bus.Profile with { Kind = PartKind.Module } };
        build.Validate();
        var terrain = new Terrain();
        var journal = new Journal();
        BattleUnit Unit() => new("a",
            new("kit", build.Id, 1, new(new(15, 15), 0)), build, terrain);
        var u = Unit();
        var standard = new Terminals(Terminals.Defaults([u], [new("a", "operator", "kit", default, false, false, second, true)]), [u], terrain, journal, _ => []);
        Check.That(standard.Resolve("operator") == "kit" && standard.State("kit/node-1") == TerminalState.Ready &&
            standard.State("kit/node-3") == TerminalState.Offline, "A catalog kit binds only its selected relay.");
        var nodes = new List<TerminalProfile> {
            new("bus", "kit", "controller", 8192, Addresses: ["kit"]),
            new("desk", "", "", 8192, Addresses: ["reader"], Station: new(u.Position, "a", new(), 500_000))
        };
        var links = new List<TransportLink>();
        foreach (string part in build.RemoteNodes!.Parts)
        {
            nodes.Add(new(part, "kit", part, 8192, true));
            links.Add(new("wire/" + part, "bus", part, ["channel"], 512, 0, Line: part));
            links.Add(new("air/" + part, part, "desk", ["channel"], 512, 0));
        }

        Terminals Rack() => new([.. nodes], [u], terrain, journal, _ => []);
        var rack = Rack();
        rack.ValidateLinks([.. links]);
        try
        {
            rack.ValidateLinks([new("air", "bus", "desk", ["channel"], 512, 0)]);
            throw new Exception("A controller in a generic module cannot bypass its wired radio kit.");
        }
        catch (InvalidDataException) { }
        Transport Network() => new([.. nodes], [.. links], [new("channel", 512)], rack.State,
            e => new(e.Line == null ? e.BytesPerSecond : rack.WiredRate(e), 1),
            new(1), journal, rack.Start, rack.Stop);
        var net = Network();
        int received = 0;
        void Send(long id)
        {
            net.TrySend(new(id, "kit", ["reader"], net.NowUs, net.NowUs + 10 * second, 512, new(Text: "data")),
                1, "bus", [new("reader", "desk")]);
            net.Start();
        }
        void Step(long duration)
        {
            u.Power = u.Allocate();
            Check.That(rack.LimitInterval(duration) == duration, "Skipped a physical event.");
            u.Power.Consume(duration, 0);
            long now = net.NowUs + duration;
            rack.Advance(duration, now);
            net.Advance(now, (_, _) => { });
            u.Payload.Recover(now, "kit", journal);
            rack.Refresh(now);
            net.Settle((_, _) => { }, (_, _) => received++);
            net.Start();
        }
        bool Request(string id, bool deploy = false) => rack.Request(
            new Command(3, "operator", "kit", FunctionKind.Controller, default, net.NowUs, net.NowUs + second)
            { Remote = new(id, deploy) }, net.NowUs).Accepted;

        long initial = u.Equipment.EnergyUj;
        Send(1);
        Step(second);
        Check.That(net.Emitting("node-1") && !net.Sending("bus"), "The relay waits for the complete wired hop.");
        Step(second / 2);
        u.Payload.ReceiveContact(u.Design.Get("node-1"), 100);
        Step(0);
        Check.That(!net.Sending("node-1") && received == 0 && rack.State("node-1") == TerminalState.Destroyed &&
            u.Payload.Operational("hull") && u.Payload.Operational("node-2") && u.Design.Get("node-3").Cargo &&
            u.Equipment.EnergyUj == initial - 3 * second, "Partial transmission spends energy; node failure is local.");
        Check.That(Request("node-2") && !Request("node-3", true), "Only one kit job can be active.");
        Step(second);
        Check.That(net.CanReach("bus", "desk") && u.Design.Get("node-3").Cargo,
            "Switching restores the route without consuming a spare.");
        u.Assembly.Design = u.Design.Cut(u.Design.Connections.First(c => c.Line == "node-2"));
        Check.That(!net.CanReach("bus", "desk") && !u.Equipment.HasSupply("node-2", u.Allocate()) &&
            rack.WiredRate(links[2]) == 0 && rack.WiredRate(links[4]) == 4096 &&
            Request("node-3", true), "Cut only the power and data declared on that line.");

        Step(second);
        u.Payload.Receive(u.Design.Get("node-3"), 0, second, net.NowUs);
        rack.Refresh(net.NowUs);
        Step(second);
        Check.That(u.Design.Get("node-3").Cargo && rack.Inspect("kit").Last().RemainingUs == 2 * second,
            "An interrupted deployment keeps the physical spare and progress.");
        var saved = Scenario.Read<TerminalSnapshot>(Scenario.Write(rack.Capture()));
        var old = u;
        u = Unit();
        u.Assembly.Design = old.Design;
        u.Payload.Restore(old.Payload.Capture(), net.NowUs);
        u.Equipment.Restore(old.Equipment.Capture());
        rack = Rack();
        rack.Restore(saved);
        var transfer = net.Capture();
        net = Network();
        net.Restore(transfer);
        u.Power = u.Allocate();
        Check.That(rack.LimitInterval(3 * second) == 2 * second, "Resume the remaining work exactly once.");
        Step(2 * second);
        Check.That(u.Equipment.EnergyUj == initial - 23 * second && u.Design.Get("node-3").Parent == null &&
            rack.State("node-3") == TerminalState.Ready && !Request("node-3", true) &&
            !Request("node-1") && !Request("node-2"), "One paid switch and one deployment survive restoration.");
        Send(4);
        Step(second);
        Step(second);
        Check.That(received == 1 && net.SentBytes == 1792, "Only the new send uses the deployed relay.");
        Send(5);
        Step(second);
        u.Payload.ReceiveContact(u.Design.Get("hull"), 100);
        Step(0);
        Check.That(!net.Sending("node-3") && u.Payload.Operational("node-3"),
            "A failed carrier disables its transmitter without destroying the separate node.");
        u.Payload.ReceiveContact(u.Design.Get("node-3"), 100);
        var empty = Rack();
        empty.Restore(Scenario.Read<TerminalSnapshot>(Scenario.Write(rack.Capture())));
        Check.That(empty.Inspect("kit").All(n => !n.Stowed && n.State != TerminalState.Ready) &&
            empty.Start("desk") && empty.LimitInterval(second) == 250_000, "No reminted spare or station energy.");
        empty.Advance(250_000, net.NowUs + 250_000);
        Check.That(empty.State("desk") == TerminalState.Offline, "Workstation energy is finite.");
    }

    private static void CheckRadio(Build first)
    {
        string file = Path.Combine(AppContext.BaseDirectory, "Scenario", "pass.json");
        var scenario = Scenario.Read<Scenario>(File.ReadAllText(file)) with { DurationUs = 3_000_000 };
        var local = scenario.Actors[0] with { Local = true, CanManageNodes = true };
        var remote = scenario.Actors[1];
        scenario.Actors[0] = local;
        scenario.Goals[0] = scenario.Goals[0] with { Function = FunctionKind.Radio, RadiusM = 100 };
        string vehicle = local.Vehicle;
        Episode Load(Build build) => Episode.Load(Scenario.Write(new Catalog(2, [build])), Scenario.Write(scenario));
        bool Ready(Episode e) => e.Inspect(vehicle).Unavailable[FunctionKind.Radio] == null;

        var unpowered = Load(first with { Design = first.Design with
        {
            Connections = [.. first.Design.Connections.Where(c => c.Service != Service.Power || c.To != "radio")]
        } });
        unpowered.RunToEnd();
        Check.That(!Ready(unpowered) && !unpowered.Results[0].Achieved && unpowered.View(remote.Actor).Self == null &&
            unpowered.Machines[0].Pose.Position != scenario.Vehicles[0].Start.Position,
            "An unwired radio stays offline without preventing local driving.");

        var kit = first.StandaloneRelay(kit: true) with { Id = first.Id };
        var working = Load(kit);
        Check.That(Ready(working) && working.Connection(remote.Vehicle, remote.Actor),
            "A selected remote radio supports its local function and the remote operator's route.");
        working.CutLine(vehicle, "node-1");
        var broken = Episode.Resume(working.Snapshot());
        broken.SetControl(vehicle, FunctionKind.Controller, false); // Prevent the local operator from selecting a spare.
        broken.RunToEnd();
        Check.That(!Ready(broken) && !broken.Results[0].Achieved, "The selected cable is required after reload.");
        working.RequestNode(local.Actor, new("node-2", false));
        var switched = Episode.Resume(working.Snapshot());
        switched.RunToEnd();
        Check.That(Ready(switched) && switched.Results[0].Achieved && switched.Nodes(vehicle)[1].Selected,
            "A completed switch restores the same radio function used by inspection and the goal.");

        Episode AtLimit(int watts) => Load(kit with { Assembly = kit.Assembly with
        {
            Battery = kit.Assembly.Battery with { OutputWatts = watts }
        } });
        var tight = AtLimit(2);
        string before = tight.Snapshot();
        Check.That(tight.Inspect(remote.Vehicle).Unavailable[FunctionKind.Radio] == null &&
            before == tight.Snapshot() && !Ready(AtLimit(1)),
            "Probe sequential 2 W hops without reserving power or requiring simultaneous transmission.");

        var outage = Load(kit with { Design = kit.Design with
        {
            Connections = [.. kit.Design.Connections.Select(c => c.To == "controller" && c.Service == Service.Power
                ? c with { Line = "supply" } : c)]
        } });
        outage.CutLine(vehicle, "supply");
        outage.RunToEnd();
        Check.That(!Ready(outage) && !outage.Results[0].Achieved && outage.Nodes(vehicle)[0].Connected,
            "An intact remote cable cannot compensate for an unpowered controller.");

        var oneWay = Load(kit with { Design = kit.Design with
        {
            Connections = [.. kit.Design.Connections.Where(c => c.From != "node-1" || c.Service != Service.Data)]
        } });
        oneWay.RunToEnd();
        Check.That(!Ready(oneWay) && !oneWay.Results[0].Achieved && oneWay.View(remote.Actor).Self != null &&
            !oneWay.Connection(remote.Actor, remote.Vehicle), "One-way telemetry cannot meet a two-way radio goal.");
    }
}
