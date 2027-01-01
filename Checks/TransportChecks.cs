namespace Nrtk;

static class TransportChecks
{
    private const long Second = 1_000_000;
    private static readonly TerminalProfile[] Nodes =
        [new("a", "", "", 8192), new("b", "", "", 1024), new("c", "", "", 1024), new("r", "", "", 1024, true)];
    private static readonly TransportResource[] Channels = [new("a", 512), new("b", 512), new("r", 512)];

    private static Message Pair(long id = 1, long due = 10 * Second) =>
        new(id, "a", ["b", "c"], 0, due, 1024, new(Text: "group"));

    public static void Run()
    {
        foreach (bool multicast in new[] { false, true })
        {
            var links = new TransportLink[]
            {
                new("ac", "a", "c", ["a"], 1024, Second / 2, Multicast: multicast),
                new("ab", "a", "b", ["a"], 1024, Second / 2, Multicast: multicast)
            };
            bool cut = false;
            int starts = 0, stops = 0;
            var arrivals = new List<(long, string)>();
            var journal = new Journal();
            var net = new Transport(Nodes, links, Channels,
                n => cut && n == "a" ? TerminalState.Offline : TerminalState.Ready,
                e => new(e.BytesPerSecond, e.Success), new(1), journal,
                _ => { starts++; return true; }, _ => stops++);
            net.TrySend(Pair(), 1, "a", [new("c", "c"), new("b", "b")]);
            net.Start();
            Check.That(net.NextUs == 2 * Second && net.Emitting("a") && net.Receiving("b") &&
                net.Receiving("c") == multicast, "Only the declared common channel may transmit two copies together.");
            while (net.NextUs != long.MaxValue)
            {
                net.Advance(net.NextUs, (_, _) => { });
                cut = net.NowUs >= (multicast ? 2 : 4) * Second;
                net.Settle((_, _) => { }, (_, address) => arrivals.Add((net.NowUs, address)));
                net.Start();
            }
            Check.That(arrivals.SequenceEqual([(2_500_000L, "b"), (multicast ? 2_500_000L : 4_500_000L, "c")]) &&
                starts == (multicast ? 1 : 2) && stops == starts && net.SentBytes == starts * 1024 &&
                journal.For("a").All(e => e.Kind is "queued" or "sending" or "sent" && !e.Detail.Contains('→')),
                "Completion releases one physical debit. Later sender loss preserves each latency and hides remote results.");
        }

        var channels = new TransportLink[]
        {
            new("ab", "a", "b", ["a"], 512, 500_000, .5, true),
            new("ac", "a", "c", ["a"], 512, 500_000, .5, true)
        };
        bool bOff = false;
        var rng = new EpisodeRandom(1);
        Transport Create() => new(Nodes, channels, Channels, n => bOff && n == "b" ? TerminalState.Offline : TerminalState.Ready,
            e => new(e.BytesPerSecond, e.Success), rng, new());
        var link = Create();
        link.TrySend(Pair(), 1, "a", [new("b", "b"), new("c", "c")]);
        link.Start();
        link.Advance(Second, (_, _) => { });
        bOff = true;
        link.Settle((_, _) => { }, (_, _) => { });
        var saved = Scenario.Write(link.Capture());
        bOff = false;
        link = Create();
        link.Restore(Scenario.Read<Transport.State>(saved));
        link.Settle((_, _) => { }, (_, _) => { });
        Check.That(link.SentBytes == 512 && !link.Receiving("b") && link.Receiving("c") && link.NextUs == 2 * Second,
            "Receiver power returning after a partial cut cannot recover missing bytes or slow remaining recipients.");
        link.Advance(2 * Second, (_, _) => { });
        var result = new List<string>();
        saved = Scenario.Write(link.Capture());
        link = Create();
        link.Restore(Scenario.Read<Transport.State>(saved));
        link.Advance(2_500_000, (_, _) => { });
        link.Settle((_, _) => { }, (_, address) => result.Add(address));
        var expected = new EpisodeRandom(1);
        expected.NextDouble();
        Check.That(result.SequenceEqual(["c"]) && rng.Capture().SequenceEqual(expected.Capture()) &&
            link.SentBytes == 1024, "Only eligible recipients draw, once at completion. Resume must not reroll.");
        SharedRate(channels);
        SharedReceiver();
        CompletionLoss(channels[0]);
        Relay();
        CommandTraffic();
        SharedPower();
        ReceiverBus();
    }

    private static void ReceiverBus()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var setup = Scenario.Read<Scenario>(Read("pass.json"));
        var build = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1);
        var bus = AssemblyDesign.Standard();
        var radio = bus.Get("radio");
        var port = bus.PortOf("radio", "bus");
        radio.Profile.Ports[Array.IndexOf(radio.Profile.Ports, port)] = port with { BytesPerSecond = 256 };
        bus = bus with { Connections = [.. bus.Connections.Select(c =>
            c.From == "radio" && c.Service == Service.Data ? c with { Line = "rx" } : c)] };
        var reader = setup.Actors[0] with { Local = true, CanDrive = false, CanUsePayload = false,
            Addresses = [new("a")] };
        var sender = reader with { Actor = "a", Local = false, Addresses = [new(reader.Actor)],
            Feeds = [new(reader.Vehicle, false)] };
        string v = reader.Vehicle;
        setup = setup with
        {
            IntervalUs = 250_000, DurationUs = 2 * Second, Mail = new(MessageBytes: 128),
            Actors = [reader, sender, sender with { Actor = "b" }, setup.Actors[1] with { Local = true }],
            Resources = Channels,
            Links = [new("a", "a", v, ["a"], 512, Second), new("b", "b", v, ["b"], 512, Second),
                new("back", v, "a", ["r"], 512, Second)]
        };
        using var battle = Episode.Load(Scenario.Write(new Catalog(2, [build with { Design = bus }])), Scenario.Write(setup));
        battle.SendMail("a", reader.Actor, "one");
        battle.SendMail("b", reader.Actor, "two");
        battle.SendMail(reader.Actor, "a", "back");
        battle.Advance(.25);
        using var resumed = Episode.Resume(battle.Snapshot());
        using var cut = Episode.Resume(battle.Snapshot());
        cut.Advance(.75);
        cut.CutLine(v, "rx");
        cut.RunToEnd();
        resumed.RunToEnd();
        battle.RunToEnd();
        Check.That(battle.View(reader.Actor).Inbox is [{ Text: "one", ReceivedUs: 1_500_000 },
                { Text: "two", ReceivedUs: 2_000_000 }] && battle.View("a").Inbox is [{ ReceivedUs: 1_500_000 }] &&
            battle.Snapshot() == resumed.Snapshot(),
            "Separate links share a 256 B/s input, while the same port can send concurrently across a save.");
        Check.That(cut.View(reader.Actor).Inbox.Count == 0 && cut.View("a").Inbox.SequenceEqual(battle.View("a").Inbox),
            "A receiver bus cut during propagation prevents delivery without recalling the completed return send.");
    }

    private static void SharedRate(TransportLink[] links)
    {
        foreach (string slow in new[] { "b", "c" })
        foreach (double source in new[] { 512d, 256d })
        {
            bool cut = false;
            var net = new Transport(Nodes, links, Channels,
                id => cut && id == slow ? TerminalState.Offline : TerminalState.Ready,
                e => new(e.To == slow ? 128 : 512, 1, source), new(1), new());
            net.TrySend(Pair(), 1, "a", [new("b", "b"), new("c", "c")]);
            net.Start();
            long finish = (long)(1024 / source * Second);
            Check.That(net.NextUs == finish && !net.Receiving(slow) && net.Receiving(slow == "b" ? "c" : "b"),
                "A slow recipient cannot exceed its own bus limit or throttle the common transmitter.");
            net.Advance(Second, (_, _) => { });
            cut = true;
            net.Settle((_, _) => { }, (_, _) => { });
            Check.That(net.NextUs == finish && net.SentBytes == source, "Receiver loss cannot accelerate multicast.");
            net.Advance(finish, (_, _) => { });
            Check.That(net.SentBytes == 1024, "A shared transfer pays its source bottleneck once.");
        }

        var busy = new Transport(Nodes, [.. links, new("rb", "r", "b", ["r"], 512, 0)], Channels,
            _ => TerminalState.Ready, e => new(512, 1, Ports: [new(e.To, "bus", "in", false)]), new(1), new());
        busy.TrySend(Pair() with { Sender = "r" }, 1, "r", [new("b", "b")]);
        busy.TrySend(Pair(2), 1, "a", [new("b", "b"), new("c", "c")]);
        busy.Start();
        busy.Advance(2 * Second, (_, _) => { });
        Check.That(busy.Capture().Sent.Select(f => f.Batch.Copies[0].Target.Address).SequenceEqual(["b", "c"]),
            "An occupied recipient misses the multicast without delaying the other recipient or receiving twice.");
    }

    private static void SharedReceiver()
    {
        var links = new TransportLink[]
        {
            new("ar", "a", "r", ["a"], 512, 0, Multicast: true),
            new("rb", "r", "b", ["r"], 512, 0, Multicast: true),
            new("rc", "r", "c", ["r"], 512, 0, Multicast: true)
        };
        Transport Network() => new(Nodes, links, Channels, _ => TerminalState.Ready,
            e => new(e.To == "r" ? 256 : 512, 1, 512), new(1), new());
        foreach (bool relay in new[] { false, true })
        {
            var net = Network();
            net.TrySend(Pair(), 1, "a", [new("b", relay ? "b" : "r"), new("c", relay ? "c" : "r")]);
            net.Start();
            Check.That(net.Receiving("r") && net.NextUs == 4 * Second,
                "Two addresses sharing a slow next hop require one transfer at the receiver's rate.");
            net.Advance(Second, (_, _) => { });
            var saved = Scenario.Write(net.Capture());
            net = Network();
            net.Restore(Scenario.Read<Transport.State>(saved));
            var received = new List<string>();
            while (net.NextUs != long.MaxValue)
            {
                net.Advance(net.NextUs, (_, _) => { });
                net.Settle((_, _) => { }, (_, address) => received.Add(address));
                net.Start();
            }
            Check.That(received.SequenceEqual(["b", "c"]) && net.NowUs == (relay ? 6 : 4) * Second &&
                net.SentBytes == (relay ? 2048 : 1024) && !net.Sending("a") && !net.Sending("r"),
                "A shared hop resumes once, releasing the sender before any separate relay transmission.");
        }
    }

    private static void CompletionLoss(TransportLink link)
    {
        foreach (bool split in new[] { false, true })
        foreach (double final in new[] { 0d, 1d })
        {
            double success = 1 - final;
            var reverse = link with { Id = "ba", From = "b", To = "a", Resources = ["b"] };
            var net = new Transport(Nodes, [link, reverse], Channels, _ => TerminalState.Ready,
                _ => new(512, success), new(1), new(), stopSender: _ => success = 1 - final);
            net.TrySend(Pair(), 1, "a", [new("b", "b")]);
            net.TrySend(Pair(2) with { Sender = "b", Recipients = ["a"] }, 1, "b", [new("a", "a")]);
            net.Start();
            success = final;
            if (split)
            {
                net.Advance(Second, (_, _) => { });
                net.Settle((_, _) => { }, (_, _) => { });
            }
            net.Advance(2 * Second, (_, _) => { }, _ => success);
            Check.That(net.Capture().Sent.Length == 2 * final && net.SentBytes == 2048,
                "Sample both completion probabilities before releasing either transmitter, independent of steps.");
        }
    }

    private static void SharedPower()
    {
        // The only data route to the radio needs a powered camera. The radio
        // itself still has direct control and higher priority on the 20 W source.
        string file = Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json");
        var build = Scenario.Read<Catalog>(File.ReadAllText(file)).Builds[0];
        var d = AssemblyDesign.Standard();
        d = d with
        {
            Parts = [.. d.Parts.Select(p => p.Id == "camera"
                ? p with { Profile = p.Profile with { Power = new(Priority: 5, DemandWatts: 1) } } : p)],
            Connections = [.. d.Connections.Where(c => c.To != "radio" || c.Service != Service.Data),
                new("camera", "bus", "radio", "bus", Service.Data)]
        };
        var supply = build.Assembly.Battery with { OutputWatts = 20 };
        build = build with { Design = d, Assembly = build.Assembly with { Battery = supply, TransmitWatts = 20 } };
        build.Validate();
        var terrain = new Terrain();
        var journal = new Journal();
        var unit = new BattleUnit("side",
            new("a", build.Id, 1, new(new(15, 15), 0)), build, terrain);
        var nodes = new TerminalProfile[] { new("a", "a", "radio", 1024),
            new("b", "", "", 1024, Station: new(unit.Position, "side", new())),
            new("c", "", "", 1024, Station: new(unit.Position, "side", new())) };
        var rack = new Terminals(nodes, [unit], terrain, journal, _ => []);
        var net = new Transport(nodes, [new("ac", "a", "c", ["a"], 512, 0), new("bc", "b", "c", ["a"], 512, 0)],
            Channels, rack.State, e => new(rack.DataRate(e.From, true), 1), new(1), journal, rack.Start, rack.Stop);
        var delivered = new List<long>();
        void Step(long now)
        {
            long elapsed = now - net.NowUs;
            unit.Allocate().Consume(elapsed, 0);
            rack.Advance(elapsed, now);
            net.Advance(now, (_, _) => { });
            net.Settle((_, _) => { }, (m, _) => delivered.Add(m.Id));
            net.Start();
        }
        long initial = unit.Equipment.EnergyUj;
        net.TrySend(Pair(), 1, "a", [new("c", "c")]);
        net.TrySend(Pair(2) with { Sender = "b" }, 1, "b", [new("c", "c")]);
        Step(0);
        Check.That(!unit.Transmitting && !net.Emitting("a") && net.Emitting("b") && net.SentBytes == 0 &&
            journal.For("a").Single().Kind == "queued", "An unfunded path must stay queued and release the channel.");
        Step(2 * Second);
        Check.That(unit.Equipment.EnergyUj == initial - 2 * Second && !unit.Transmitting,
            "Only the camera draws standby power while the radio is blocked.");
        unit.Assembly.Design = d with { Connections = [.. d.Connections.Select(c =>
            c.To == "camera" && c.Service == Service.Power ? c with { From = "generator" } : c)] };
        Step(2 * Second);
        Step(4 * Second);
        Check.That(delivered.SequenceEqual([2L, 1L]) && net.SentBytes == 2048 &&
            unit.Equipment.EnergyUj == initial - 42 * Second &&
            journal.For("a").Select(e => e.Kind).SequenceEqual(["queued", "sending", "sent"]),
            "Restoring camera supply permits exactly one paid send before the original deadline.");
    }

    private static void CommandTraffic()
    {
        bool open = false, alternate = false;
        using var journal = new Journal();
        Transport Create() => new([.. Nodes, new("s", "", "", 1024, true)],
            [new("ar", "a", "r", ["a"], 512, 0), new("rb", "r", "b", ["r"], 512, 0),
             new("as", "a", "s", ["a"], 512, 0), new("sb", "s", "b", ["b"], 512, 0)],
            Channels, id => id == "s" && !alternate ? TerminalState.Offline : TerminalState.Ready,
            edge => new(edge.BytesPerSecond, 1), new(1), journal, id => id != "r" || open, commandModel: true);
        var net = Create();
        var arrivals = new List<long>();
        void Send(long id, string? stream, int bytes = 512)
        {
            var m = new Message(id, "a", ["b"], net.NowUs, 20 * Second, bytes, new(Text: "test"), ReplaceKey: stream);
            net.TrySend(m, 1, "a", [new("b", "b")]);
            net.Start();
        }
        void Step()
        {
            net.Advance(net.NextUs, (_, _) => { });
            net.Settle((_, _) => { }, (m, _) => arrivals.Add(m.Id));
            net.Start();
        }

        Send(1, "A"); Step();
        Send(2, "B"); Step();
        Send(3, "A"); Step();
        var state = net.Capture();
        Check.That(state.Waiting.Length == 2 && state.Waiting.Single(b => b.Message.Id == 3).QueuedUs == Second,
            "The refreshed stream keeps the relay slot's turn and the new packet's own timestamps.");
        net = Create();
        net.Restore(Scenario.Read<Transport.State>(Scenario.Write(state)));
        Send(4, null); Step();
        Check.That(net.Capture().Waiting.Length == 2 && net.Capture().Waiting.Any(b => b.Message.Id == 4),
            "A full relay admits a discrete message by displacing only a waiting snapshot.");
        alternate = true;
        Send(5, "C");
        Check.That(net.Receiving("s"), "Another equally short powered path takes new traffic while the first relay is full.");
        open = true;
        net.Start();
        Check.That(net.Capture().Sending.Single(a => a.Batch.Node == "r").Batch.Message.Id == 4,
            "Control traffic leaves before background updates without preempting an active transmission.");
        while (net.NextUs != long.MaxValue) Step();
        Check.That(arrivals.Count == 3 && arrivals.Contains(4) && arrivals.Contains(5) && !arrivals.Contains(1),
            "Only accepted current packets can arrive, each after both physical hops.");
    }

    private static void Relay()
    {
        var links = new TransportLink[]
        {
            new("ar", "a", "r", ["a"], 512, 0), new("rb", "r", "b", ["r"], 512, 0),
            new("ab", "a", "b", ["a"], 512, 0), new("ac", "a", "c", ["b", "a"], 512, 0),
            new("bc", "b", "c", ["b"], 512, 0)
        };
        foreach (bool destroyed in new[] { false, true })
        {
            bool direct = false, busy = true;
            var relay = TerminalState.Ready;
            var journal = new Journal();
            var net = new Transport(Nodes, links, Channels, node => node == "r" ? relay : TerminalState.Ready,
                e => new(e.Id == "ab" && !direct ? 0 : 512, 1), new(1), journal, id => id != "r" || !busy);
            var received = new List<long>();
            void Step(long us)
            {
                net.Advance(us, (_, _) => { });
                net.Settle((_, _) => { }, (m, _) => received.Add(m.Id));
                net.Start();
            }
            net.TrySend(Pair(), 1, "a", [new("b", "b")]);
            net.TrySend(Pair(2), 1, "a", [new("b", "b")]);
            net.TrySend(Pair(3), 1, "a", [new("c", "c")]);
            net.TrySend(Pair(4) with { Sender = "b" }, 1, "b", [new("c", "c")]);
            Step(0);
            Check.That(net.Sending("b") && net.Receiving("r") && !net.Sending("r"),
                "An unavailable shared path cannot seize a subset of resources. Relays cannot transmit a fragment.");
            direct = true;
            Step(2 * Second);
            Step(4 * Second);
            Check.That(received.SequenceEqual([4L]) && journal.Entries.Any(e => e.Source == "r" && e.Kind == "overflow"),
                "The second fixed path must not switch to a new direct route or overflow the busy relay.");
            relay = destroyed ? TerminalState.Destroyed : TerminalState.Offline;
            Step(4 * Second);
            relay = TerminalState.Ready;
            busy = false;
            Step(4 * Second);
            Step(6 * Second);
            Check.That(received.Contains(1) != destroyed && received.Contains(3) && !received.Contains(2),
                "Only power loss preserves accepted relay buffers. No transit retry or free bypass.");
            if (destroyed) continue;
            direct = false;
            net.TrySend(Pair(5), 1, "a", [new("b", "b")]);
            Step(6 * Second);
            Step(8 * Second);
            relay = TerminalState.Offline;
            Step(9 * Second);
            Check.That(journal.Entries.Last() is { Kind: "interrupted", Source: "r", Audience: null } &&
                journal.For("a").Last().Kind == "sent",
                "A relay losing its own transmitter cannot disclose that interruption to the original sender.");
        }
    }
}
