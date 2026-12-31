namespace Nrtk;

static class MapShotDirectionChecks
{
    public static void Run()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json");
        var basis = Scenario.Read<Catalog>(File.ReadAllText(file)).Get("Гранит", 1);
        var drawing = MapDrawing.From(basis);
        var before = new Telemetry("Своя", 1, 0, new(new(40, 80), .75), 10, 3, true, true, true, null)
        { Devices = [new("payload", FunctionKind.Payload, "Заряд", 3, 0, null)] };
        var after = before with
        {
            Sequence = 2, SampleUs = 1_000_000, Charges = 2,
            LastResult = new(17, true, "", 500_000, "payload", "Заряд"),
            Devices = [before.Devices[0] with { Charges = 2 }]
        };
        var intent = new Command(0x1200000011, "Автор", "Своя", FunctionKind.Payload, new(60, 100), 100_000, 2_000_000)
        { Part = "payload", Load = "Заряд" };
        bool Has(Command c, Telemetry b, Telemetry a, MapDrawing? d = null) =>
            MapShotDirections.TryReported("Автор", c, b, a, d ?? drawing, out _);
        Check.That(MapShotDirections.TryReported("Автор", intent, before, after, drawing, out double heading),
            "A new delivered accepted shot may use its own exact matched outgoing target.");
        var payload = drawing.Parts.Single(p => p.Id == "payload");
        var origin = new Transform3(before.Pose.Position.X, before.Pose.Position.Y, 0, before.Pose.Heading).Then(payload.Pose);
        Check.That(Math.Abs(heading - Math.Atan2(intent.Target.Y - origin.Y, intent.Target.X - origin.X)) < 1e-12 &&
            Math.Abs(heading - before.Pose.Heading) > .01,
            "The upper module faces the known outgoing ray from its reported mount, independently of hull heading.");
        Check.That(!Has(intent with { Id = 18 }, before, after) && !Has(intent with { Actor = "Другой" }, before, after) &&
            !Has(intent with { Vehicle = "Чужая" }, before, after) && !Has(intent with { Part = "camera" }, before, after) &&
            !Has(intent with { Load = "Другая" }, before, after) && !Has(intent with { IssuedUs = 600_000 }, before, after) &&
            !Has(intent with { ExpiresUs = 400_000 }, before, after),
            "Unmatched identity, source, device, load and command lifetime never supply a firing direction.");
        Check.That(!Has(intent, before, after with { LastResult = after.LastResult with { Accepted = false } }) &&
            !Has(intent, before, after with { Devices = before.Devices }) &&
            !Has(intent, before, after with { NavigationAvailable = false }) &&
            !Has(intent, after, after with { Sequence = 3, SampleUs = 2_000_000 }) &&
            !Has(intent, before, after with { Devices = [after.Devices[0] with { WorkReachM = 2 }] }),
            "Refusal, intent without actual ammo use, missing navigation, repeated old acceptance and engineering work never turn a gun.");
        foreach (var excluded in new[] { MapPayloadKind.Drop, MapPayloadKind.SingleUse,
                     MapPayloadKind.Clearance, MapPayloadKind.Light, MapPayloadKind.Obscurant })
            Check.That(!Has(intent, before, after, drawing with { Parts = [.. drawing.Parts.Select(p =>
                p.Id == "payload" ? p with { PayloadKinds = MapPayloadKind.Point | excluded } : p)] }),
                "Conditional loads, engineering and environmental devices never acquire a visual gun bearing.");
        Check.That(!Has(intent, before, after, drawing with { Parts = [.. drawing.Parts.Select(p =>
            p.Id == "payload" ? p with { Installed = false } : p)] }),
            "Carried or detached hardware cannot be treated as an installed firing module.");

        var joint = PartTemplates.Create(PartKind.Joint);
        var design = basis.Design with
        {
            Parts = [.. basis.Design.Parts.Where(p => p.Id != "payload"),
                new("yaw", joint, "hull", "deck", default, Offset: .2),
                basis.Design.Get("payload") with { Parent = "yaw", Mount = "top" }],
            Connections = [.. basis.Design.Connections, new("controller", "bus", "yaw", "bus", Service.Control),
                new("battery", "out", "yaw", "in", Service.Power)]
        };
        design.Validate();
        var initial = MapDrawing.From(basis with { Design = design });
        var current = MapDrawing.From(basis with { Design = design with
            { Parts = [.. design.Parts.Select(p => p.Id == "yaw" ? p with { Offset = 1.1 } : p)] } });
        var reported = MapJointPose.Part(initial, initial.Parts.Single(p => p.Id == "payload"),
            [new("yaw", "", joint.Joint, 1.1, false, false, false, null, false)]);
        var actual = current.Parts.Single(p => p.Id == "payload").Pose;
        Check.That(Math.Abs(reported.X - actual.X) < 1e-9 && Math.Abs(reported.Y - actual.Y) < 1e-9 &&
            Math.Abs(reported.Z - actual.Z) < 1e-9 && Math.Abs(reported.Yaw - actual.Yaw) < 1e-9,
            "The same delivered mechanical offset gives the renderer and reported shot the genuine relative part pose.");
        ImmediateLocalRelease();
    }
    private sealed class Orders(long cycle, Request request) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) =>
            ValueTask.FromResult(new ProgramReply(call.Id.Cycle == cycle
                ? [new ActorAction { Command = request }] : [], "release boundary fixture"));
    }

    private static void ImmediateLocalRelease()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var basis = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1);
        var shooter = pass.Actors[0] with
        { Local = true, CanDrive = false, Program = new("fixture-fire", "1", External: true) };
        var setup = pass with
        {
            PlayerSide = shooter.Side, DurationUs = 10_000_000,
            Actors = [shooter, pass.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false }]
        };
        using var run = Episode.Load(Scenario.Write(new Catalog(2, [basis])), Scenario.Write(setup));
        run.Bind(shooter.Actor, new Orders(3, new(FunctionKind.Payload, new(60, 100))));
        var drawing = run.KnownMapDrawing(shooter.Actor, shooter.Vehicle)!;
        var before = run.View(shooter.Actor).Self!;
        for (int i = 0; i < 100 && !run.Finished; i++)
        {
            run.Advance(.1);
            var after = run.View(shooter.Actor).Self!;
            if (after.Charges < before.Charges)
            {
                Check.That(before.SampleUs == 3_000_000 && after.SampleUs == 4_000_000 &&
                    after.LastResult is { Accepted: true, AtUs: 3_000_000 } &&
                    BattlePresentation.ConfirmedRelease(before, after) is { TimeUs: 3_000_000 },
                    "A real immediate local shot after the t3 sample is confirmed when t4 delivers its consumed stock.");
                var command = run.EventsFor(shooter.Actor).Select(e => e.Request)
                    .First(c => c?.Function == FunctionKind.Payload)!;
                Check.That(MapShotDirections.TryReported(shooter.Actor, command, before, after, drawing, out double aim) &&
                    double.IsFinite(aim) && BattlePresentation.ConfirmedRelease(after,
                        after with { Sequence = after.Sequence + 1, SampleUs = after.SampleUs + 1_000_000 }) == null,
                    "The own matched command supplies a direction exactly once after actual local discharge.");
                Console.WriteLine($"Boundary release: before={before.SampleUs}; after={after.SampleUs}; accepted={after.LastResult!.AtUs}; stock={before.Charges}->{after.Charges}; bearing={aim:R}");
                return;
            }
            if (after.Sequence > before.Sequence) before = after;
        }
        throw new Exception("Local boundary fixture did not discharge.");
    }

}
