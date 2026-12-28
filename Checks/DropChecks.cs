namespace Nrtk;

static class DropChecks
{
    private sealed class Receiver(bool leaveEarly = false) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            Request? order = call.Id.Cycle switch
            {
                1 when leaveEarly => new(FunctionKind.Drive, new(58, 84)),
                1 => new(FunctionKind.Drive, new(50.5, 84)),
                4 => new(FunctionKind.Drive, new(58, 84)),
                _ => null
            };
            return ValueTask.FromResult(new ProgramReply(order == null ? [] : [new() { Command = order }], "Приём"));
        }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var build = Scenario.Read<Catalog>(Read("catalog.json")).Builds[0];
        // The receiver has a flat upper face. Keep its instruments inside the hull.
        var frame = build.Design;
        var parts = frame.Parts.Where(p => p == frame.Root || p.Parent != null).Select(p =>
            p == frame.Root ? p with { Profile = p.Profile with
            {
                Ports = [.. p.Profile.Ports.Select(port => port.Id switch
                {
                    "drive" => port,
                    "deck" => port with { At = new(0, 4, 19.75) },
                    _ => port with { At = new(0, 0, -.15) }
                })]
            } } : p).ToArray();
        var recipient = build with { Design = frame with { Parts = parts } };
        var cargo = new Part("box", PartTemplates.Create(PartKind.Cargo) with
            { Resistance = new(30, 0, 0) { Contact = new(.01, 0) } }, "hull", "deck", default, Cargo: true);
        var carrier = build with { Id = "Подъёмник", Design = frame with { Parts = [.. parts, cargo] } };
        var actor = scenario.Actors[1] with { Local = true, CanUsePayload = false, Program = new("receive", "1", External: true) };
        var setup = scenario with
        {
            DurationUs = 6_000_000,
            Actors = [scenario.Actors[0] with { Local = true, CanDrive = false, CanUsePayload = false }, actor],
            Vehicles = [scenario.Vehicles[0] with { BuildId = carrier.Id, Start = new(new(50, 80), 0) },
                scenario.Vehicles[1] with { Start = new(new(47, 84), 0) }]
        };
        string a = setup.Vehicles[0].Vehicle, b = actor.Vehicle;
        using var run = Episode.Load(Scenario.Write(new Catalog(2, [carrier, recipient])), Scenario.Write(setup));
        var pilot = new Receiver();
        PayloadDropChecks.Direct(setup, carrier, recipient, cargo, pilot);
        run.Bind(actor.Actor, pilot);
        var box = run.PartState(a, cargo.Id);
        var hull = run.PartState(b, "hull");
        Check.That(run.RequestMechanical(a, new(cargo.Id, MechanicalAction.Release)) == null &&
            Math.Abs(run.Loose(a).Single().BaseZ!.Value - 20) < 1e-8, "Release at the mounted height.");
        run.Advance(1);
        Check.That(run.RequestMechanical(a, new(cargo.Id, MechanicalAction.Cancel)) != null &&
            run.Inspect(a).Mechanics.FallSpeedMps == 9.81 &&
            Math.Abs(run.Loose(a).Single().BaseZ!.Value - 15.095) < 1e-8, "Gravity cannot be cancelled.");
        using var falling = Episode.Resume(run.Snapshot());
        falling.Bind(actor.Actor, pilot);
        run.Advance(2);
        var hits = run.Events.Where(e => e.Kind == "contact").ToArray();
        // After 15 / 9.81 seconds the load reaches its terminal speed.
        double impactUs = Math.Ceiling(((20 - .6) / 15 + 7.5 / 9.81) * 1e6);
        double severity = 3d * 30 / (3 + 30) * (15 * 15 + 3 * 3);
        Check.That(hits.Length == 2 && hits.All(h => h.TimeUs == impactUs) &&
            Math.Abs(run.Loose(a).Single().BaseZ!.Value - .6) < 1e-7 &&
            Math.Abs(box.Durability - run.PartState(a, cargo.Id).Durability - .01 * severity) < 1e-6 &&
            Math.Abs(hull.Durability - run.PartState(b, "hull").Durability - .02 * (severity - 5)) < 1e-6,
            "An arriving vehicle catches the load. Both sides take damage exactly once.");
        using var resting = Episode.Resume(run.Snapshot());
        resting.Bind(actor.Actor, pilot);
        run.RunToEnd();
        falling.RunToEnd();
        resting.RunToEnd();
        double lostUs = Math.Ceiling((1 + double.Hypot(.45, .45) / 2 - .5) / 3 * 1e6);
        double floorUs = 4_000_000 + lostUs + Math.Ceiling(Math.Sqrt(1.2 / 9.81) * 1e6);
        Check.That(run.Events.Count(e => e.Kind == "contact") == 3 &&
            Math.Abs(run.Events.Last(e => e.Kind == "contact").TimeUs - floorUs) <= 1 &&
            run.PartState(a, cargo.Id).Serial == box.Serial && Math.Abs(run.Loose(a).Single().BaseZ!.Value) < 1e-7 &&
            run.Snapshot() == falling.Snapshot() && run.Snapshot() == resting.Snapshot(),
            "Losing support starts a new fall of the same serial. Both checkpoints reproduce the result.");

        setup.Vehicles[1] = setup.Vehicles[1] with { Start = new(new(45.5, 84), 0) };
        using var late = Episode.Load(Scenario.Write(new Catalog(2, [carrier, recipient])), Scenario.Write(setup));
        late.Bind(actor.Actor, pilot);
        Check.That(late.RequestMechanical(a, new(cargo.Id, MechanicalAction.Release)) == null, "Release over a late receiver.");
        late.RunToEnd();
        var side = late.Events.Where(e => e.Kind == "contact").ToArray();
        Check.That(side.Length == 3 && side[0].TimeUs == side[1].TimeUs && side[2].TimeUs > side[1].TimeUs &&
            late.PartState(a, cargo.Id).Durability < box.Durability - .01 * 3 * 15 * 15 &&
            !late.Footprint(b).Any(body => body.Overlaps(late.Loose(a).Single(), late.Terrain)),
            "A receiver reaching the side of a falling load cannot pass through it.");

        setup.Vehicles[1] = setup.Vehicles[1] with { Start = new(new(50, 84), 0) };
        using var left = Episode.Load(Scenario.Write(new Catalog(2, [carrier, recipient])), Scenario.Write(setup));
        left.Bind(actor.Actor, new Receiver(true));
        Check.That(left.RequestMechanical(a, new(cargo.Id, MechanicalAction.Release)) == null,
            "An object below the free separation pose does not block release.");
        left.RunToEnd();
        Check.That(left.Events.Single(e => e.Kind == "contact").Source == a &&
            left.PartState(b, "hull") == hull && Math.Abs(left.Loose(a).Single().BaseZ!.Value) < 1e-7,
            "A vehicle that leaves before impact receives no damage and supplies no support.");

        // A loose part is a real damage recipient, separate from its owner.
        var support = new Part("stand", PartTemplates.Create(PartKind.Generator), null, null, new(0, 4, .3));
        recipient = recipient with { Design = recipient.Design with { Parts = [.. parts, support] } };
        setup.Vehicles[1] = setup.Vehicles[1] with { Start = new(new(50, 80), 0) };
        setup.Vehicles[0] = setup.Vehicles[0] with { Start = new(new(50, 88), Math.PI) };
        setup.Actors[1] = actor with { Program = scenario.Actors[1].Program, CanDrive = false };
        using var loose = Episode.Load(Scenario.Write(new Catalog(2, [carrier, recipient])), Scenario.Write(setup));
        var stand = loose.PartState(b, support.Id);
        Check.That(loose.RequestMechanical(a, new(cargo.Id, MechanicalAction.Release)) == null, "Release over a loose receiver.");
        loose.RunToEnd();
        Check.That(loose.Events.Count(e => e.Kind == "contact") == 2 &&
            loose.PartState(b, support.Id).Durability < stand.Durability && loose.PartState(b, "hull") == hull &&
            Math.Abs(loose.Loose(a).Single().BaseZ!.Value - .6) < 1e-7, "Only the two touching parts take damage.");
    }
}
