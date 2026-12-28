namespace Nrtk;

static class LinksChecks
{
    private static readonly Command Drive = new(1, "a", "v", FunctionKind.Drive, new(2, 3), 0, 8_000_000);
    private static readonly Reading Sample = new(
        new("v", 1, 0, default, 4000, 3, true, true, true, null), new("v", 0, new(5, 6), 1), 2);

    public static void Run()
    {
        var design = AssemblyDesign.Standard();
        var camera = design.Get("camera");
        var port = design.PortOf("camera", "bus");
        camera.Profile.Ports[Array.IndexOf(camera.Profile.Ports, port)] = port with { BytesPerSecond = 256 };
        design = design with
        {
            Connections = [.. design.Connections.Where(c => c.From != "radio" || c.Service != Service.Data),
                new("radio", "bus", "camera", "bus", Service.Data)]
        };
        design.Validate();
        double forward = VehicleLink.DataRate(design, "radio", "controller", _ => true);
        double back = VehicleLink.DataRate(design, "controller", "radio", _ => true);

        var journal = new Journal();
        bool online = true;
        Transport Create() => new([new("a", "", "", 1024), new("v", "", "", 1024)],
            [new("command", "a", "v", ["out"], 512, 500_000),
             new("reading", "v", "a", ["back"], 512, 500_000)],
            [new("out", 512), new("back", 512)],
            id => id == "v" && !online ? TerminalState.Offline : TerminalState.Ready,
            e => new(e.Id == "command" ? forward : back, 1), new(1), journal);
        var link = Create();
        List<Command> commands = [];
        List<Reading> readings = [];
        void Step(long us)
        {
            link.Advance(us, (_, _) => { });
            link.Settle((_, _) => { }, (m, _) =>
            {
                if (m.Body.Command != null) commands.Add(m.Body.Command);
                if (m.Body.Reading != null) readings.Add(m.Body.Reading);
            });
            link.Start();
        }
        void Send(long id = 1, long due = 10_000_000) =>
            link.TrySend(new(id, "a", ["v"], link.NowUs, due, 1024, new(Drive with { Id = id })),
                1, "a", [new("v", "v")]);
        void Read(Reading value, int bytes = 1024) =>
            link.TrySend(new(100 + value.Self.Sequence, "v", ["a"], link.NowUs, 10_000_000, bytes,
                new(Reading: value), ReplaceKey: "v"), 1, "v", [new("a", "a")]);
        void Resume()
        {
            var saved = Scenario.Write(link.Capture());
            link = Create();
            link.Restore(Scenario.Read<Transport.State>(saved));
        }
        void Reset()
        {
            commands.Clear();
            readings.Clear();
            journal = new();
            link = Create();
            online = true;
            forward = back = 512;
        }

        Send();
        Read(Sample);
        Step(0);
        Step(2_000_000);
        Step(2_500_000);
        Check.That(forward == 256 && back == 4096 && link.NextUs == 4_000_000 &&
            VehicleLink.DataRate(design, "radio", "controller", id => id != "camera") == 0,
            "Only the relayed command slows down or loses its path on relay failure.");
        Resume();
        forward = 128;
        Step(3_000_000);
        Check.That(link.NextUs == 5_000_000 && link.SentBytes == 1024 + 768,
            "A slower route retains the sent bytes. The remaining 256 bytes take another two seconds.");

        Reset();
        Send();
        Read(Sample);
        Step(0);
        Check.That(link.Sending("v") && link.NextUs == 2_000_000,
            "Each direction must send 1,024 bytes at 512 B/s concurrently.");
        back = 0;
        Step(1_999_999);
        Check.That(!link.Sending("v"), "A cut must end radio draw immediately.");
        back = 512;
        Step(2_000_000);
        Step(2_499_999);
        Check.That(commands.Count == 0 && readings.Count == 0, "Latency starts after transmission.");
        Step(2_500_000);
        Check.That(commands.SequenceEqual([Drive]) && readings.Count == 0 && link.NextUs == long.MaxValue,
            "An interrupted return must not recover on reconnection or stop a command.");
        Check.That(journal.For("a").Select(e => (e.Kind, e.TimeUs)).SequenceEqual(
            [("queued", 0L), ("sending", 0L), ("sent", 2_000_000L)]),
            "The sender sees local progress without learning remote delivery or a reverse cut.");

        Reset();
        Read(Sample);
        Step(0);
        online = false;
        Step(2_000_000);
        Check.That(!link.Sending("v") && readings.Count == 0, "Latency consumes no transmitter energy.");
        Step(2_500_000);
        Check.That(readings.SequenceEqual([Sample]), "Power loss at completion cannot revoke a sent reading.");

        Reset();
        Read(Sample);
        Send();
        Step(0);
        Step(1_000_000);
        Read(Sample with { Self = Sample.Self with { Sequence = 2, SampleUs = 1_000_000 } });
        Send(2);
        Resume();
        Step(1_500_000);
        var latest = Sample with { Self = Sample.Self with { Sequence = 3, SampleUs = 1_500_000 } };
        Read(latest);
        Read(latest with { Self = latest.Self with { Sequence = 4 } }, 1025);
        Send(3);
        Step(2_000_000);
        Resume();
        Step(2_500_000);
        Step(4_000_000);
        Step(4_500_000);
        Check.That(readings.SequenceEqual([Sample, latest]) && commands.Select(c => c.Id).SequenceEqual([1L, 2L])
            && journal.Entries.Any(e => e.Kind == "overflow" && e.CommandId == 3),
            "Only waiting readings may be replaced. Overflow preserves the old command and last fitting snapshot.");

        Reset();
        Send(due: 2_500_000);
        Step(0);
        Step(2_000_000);
        Step(2_500_000);
        Check.That(commands.Count == 0 && journal.Entries.Last().Kind == "expired"
            && journal.For("a").Last().Kind == "sent",
            "A deadline at arrival blocks delivery without notifying the sender of in-flight expiry.");

        Reset();
        link.TrySend(new(41, "v", ["a"], 0, 2_500_000, 1024, new(Reading: Sample)),
            2, "v", [new("a", "a")]);
        Step(0);
        Step(2_000_000);
        Step(2_500_000);
        var expired = journal.Index.Highlights().Single();
        Check.That(expired.Kind == "expired" && expired.Source == "v" &&
            expired.Detail == "Телеметрия · замер №1 → a · срок доставки истёк · пакет №41 · попытка 2" &&
            journal.Entries[expired.Order - 1].Audience == null && journal.For("v").Last().Kind == "sent" &&
            journal.For("a").Count == 0,
            "Only research links an expired reading to its sample, recipient and distinct packet number.");

        Reset();
        Send(due: 1_000_000);
        Read(Sample);
        Step(0);
        Send(2, 1_000_000);
        Step(1_000_000);
        Check.That(journal.For("a").Where(e => e.Kind == "expired").Select(e => e.CommandId)
            .SequenceEqual([1L, 2L]),
            "Only local command deadlines are visible, both during transmission and in the queue.");

        foreach (bool sent in new[] { false, true })
        {
            Reset();
            Send();
            Step(0);
            if (sent) Step(2_000_000);
            online = false;
            Step(sent ? 2_500_000 : 1_000_000);
            Check.That(journal.Entries.Last().Kind == (sent ? "lost" : "interrupted") &&
                journal.For("a").Last().Kind == (sent ? "sent" : "sending") && link.SentBytes == (sent ? 1024 : 512),
                "Remote power loss must not disclose interruption, refund partial bytes or reveal a failed receipt.");
        }
    }
}
