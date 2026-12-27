namespace Nrtk;

static class TerminalChecks
{
    public static void Run()
    {
        const long second = 1_000_000;
        string file = Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json");
        var build = Scenario.Read<Catalog>(File.ReadAllText(file)).Builds[0].StandaloneRelay(kit: true);
        var terrain = new Terrain();
        var journal = new Journal();
        BattleUnit Unit() => new(new("a", "operator", "kit", default, false, false, second, true),
            new("kit", build.Id, 1, new(new(15, 15), 0)), build, terrain, journal);
        var u = Unit();
        var standard = new Terminals(Terminals.Defaults([u]), [u], terrain, journal, _ => []);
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
}
