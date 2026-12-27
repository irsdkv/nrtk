namespace Nrtk;

static class LinksChecks
{
    private static readonly RadioProfile Radio = new(512, 1024, 1024, 500_000, 10_000_000, 1024);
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
        var slow = new VehicleLink("a", "v", Radio, new Journal());
        slow.Send(Drive);
        slow.Send(Sample);
        slow.Advance(0, true, true, _ => { }, _ => { }, commandRate: forward, readingRate: back);
        slow.Advance(2_000_000, true, true, _ => { }, _ => { });
        slow.Advance(2_500_000, true, true, _ => { }, _ => { });
        Check.That(forward == 256 && back == 4096 && slow.NextUs == 4_000_000 &&
            VehicleLink.DataRate(design, "radio", "controller", id => id != "camera") == 0,
            "Only the relayed command slows down or loses its path on relay failure.");

        var reduced = new VehicleLink("a", "v", Radio, new Journal());
        reduced.Restore(slow.Capture());
        reduced.Advance(3_000_000, true, true, _ => { }, _ => { }, commandRate: 128);
        Check.That(reduced.NextUs == long.MaxValue && slow.NextUs == 4_000_000,
            "A slower route cannot complete a saved transmission at the original rate.");

        var journal = new Journal();
        var link = new VehicleLink("a", "v", Radio, journal);
        List<Command> commands = [];
        List<Reading> readings = [];
        void Step(long us, bool radio = true, bool back = true) =>
            link.Advance(us, radio, back, commands.Add, readings.Add);

        link.Send(Drive);
        link.Send(Sample);
        Step(0);
        Check.That(link.Transmitting && link.NextUs == 2_000_000,
            "Each direction must send 1,024 bytes at 512 B/s concurrently.");
        Step(1_999_999, back: false);
        Check.That(!link.Transmitting, "A cut must end radio draw immediately.");
        Step(2_000_000);
        Step(2_499_999);
        Check.That(commands.Count == 0 && readings.Count == 0, "Latency starts after transmission.");
        Step(2_500_000);
        Check.That(commands.SequenceEqual([Drive]) && readings.Count == 0 && link.NextUs == long.MaxValue,
            "An interrupted return must not recover on reconnection or stop a command.");
        Check.That(journal.For("a").Select(e => (e.Kind, e.TimeUs)).SequenceEqual(
            [("queued", 0L), ("sending", 0L), ("sent", 2_000_000L)]),
            "The sender sees local progress without learning remote delivery or a reverse cut.");

        link.Local(Drive, commands.Add);
        link.Send(Drive with { Target = default });
        link.Local(Drive with { Id = 2, IssuedUs = 2_500_000 }, commands.Add);
        Check.That(commands.Count == 2 && commands[1].Id == 2 && journal.Entries.Any(e => e.Kind == "conflict"),
            "Local access is immediate, but neither path may reapply or change an operation.");

        link = new VehicleLink("a", "v", Radio, new Journal());
        link.Send(Sample);
        Step(0);
        Step(2_000_000, radio: false);
        Check.That(!link.Transmitting && readings.Count == 0, "Latency consumes no transmitter energy.");
        Step(2_500_000, radio: false);
        Check.That(readings.SequenceEqual([Sample]), "Power loss at completion cannot revoke a sent reading.");

        journal = new Journal();
        link = new VehicleLink("a", "v", Radio, journal);
        commands.Clear();
        readings.Clear();
        link.Send(Sample);
        link.Send(Drive);
        Step(0);
        Step(1_000_000);
        link.Send(Sample with { Self = Sample.Self with { Sequence = 2, SampleUs = 1_000_000 } });
        link.Send(Drive with { Id = 2, IssuedUs = 1_000_000 });
        Step(1_500_000);
        var latest = Sample with { Self = Sample.Self with { Sequence = 3, SampleUs = 1_500_000 } };
        link.Send(latest);
        link.Send(Drive with { Id = 3, IssuedUs = 1_500_000 });
        var queued = link.Capture();
        link = new VehicleLink("a", "v", Radio, journal);
        link.Restore(queued);
        Step(2_000_000);
        var saved = System.Text.Json.JsonSerializer.Serialize(link.Capture());
        link = new VehicleLink("a", "v", Radio, journal);
        link.Restore(System.Text.Json.JsonSerializer.Deserialize<VehicleLink.State>(saved)!);
        link.Send(Drive);
        Check.That(journal.Entries.Last().Kind == "duplicate",
            "A resumed link cannot execute an already issued operation twice.");
        Step(2_500_000);
        Step(4_000_000);
        Step(4_500_000);
        Check.That(readings.SequenceEqual([Sample, latest]) && commands.Select(c => c.Id).SequenceEqual([1L, 2L])
            && journal.Entries.Any(e => e.Kind == "overflow" && e.CommandId == 3),
            "Only waiting readings may be replaced. A full command queue preserves the older command.");

        journal = new Journal();
        link = new VehicleLink("a", "v", Radio with { LifetimeUs = 2_500_000 }, journal);
        commands.Clear();
        link.Send(Drive);
        Step(0);
        Step(2_000_000);
        Step(2_500_000);
        Check.That(commands.Count == 0 && journal.Entries.Last().Kind == "expired"
            && journal.For("a").Last().Kind == "sent",
            "A deadline at arrival blocks delivery without notifying the sender of in-flight expiry.");

        journal = new Journal();
        link = new VehicleLink("a", "v", Radio with { LifetimeUs = 1_000_000 }, journal);
        link.Send(Drive);
        link.Send(Sample);
        Step(0);
        link.Send(Drive with { Id = 2 });
        Step(1_000_000);
        Check.That(journal.For("a").Where(e => e.Kind == "expired").Select(e => e.CommandId)
            .SequenceEqual([1L, 2L]),
            "Only local command deadlines are visible, both during transmission and in the queue.");

        foreach (bool sent in new[] { false, true })
        {
            journal = new Journal();
            link = new VehicleLink("a", "v", Radio, journal);
            link.Send(Drive);
            Step(0);
            if (sent) Step(2_000_000);
            Step(sent ? 2_500_000 : 1_000_000, radio: false);
            Check.That(journal.Entries.Last().Kind == (sent ? "lost" : "interrupted")
                && journal.For("a").Last().Kind == (sent ? "sent" : "sending"),
                "Remote power loss must not disclose interruption or a failed receipt.");
        }
    }
}
