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
        CompletionLoss(channels[0]);
        Relay();
        SharedPower();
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
            Check.That(net.NextUs == finish, "A receiver-specific limit cannot set the common transmitter rate.");
            net.Advance(Second, (_, _) => { });
            cut = true;
            net.Settle((_, _) => { }, (_, _) => { });
            Check.That(net.NextUs == finish && net.SentBytes == source, "Receiver loss cannot accelerate multicast.");
            net.Advance(finish, (_, _) => { });
            Check.That(net.SentBytes == 1024, "A shared transfer pays its source bottleneck once.");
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
        var unit = new BattleUnit(new("side", "operator", "a", default, false, false, Second, true),
            new("a", build.Id, 1, new(new(15, 15), 0)), build, terrain, journal);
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
        }
    }
}
