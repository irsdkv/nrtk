namespace Nrtk;

static class MechanicsChecks
{
    public static void Run()
    {
        CheckTurnEnvelope();
        var design = AssemblyDesign.Standard();
        var winch = new Part("winch", PartTemplates.Create(PartKind.Winch), "hull", "deck", new(0, 0, 1));
        var load = new Part("load", PartTemplates.Create(PartKind.Cargo), "winch", "hook", default, Cargo: true);
        design = design with
        {
            Parts = [.. design.Parts, winch, load],
            Connections = [.. design.Connections,
                new("battery", "out", "winch", "in", Service.Power),
                new("controller", "bus", "winch", "bus", Service.Control)]
        };
        design.Validate();
        var pose = new Pose(new(80, 80), Math.PI / 2);
        var assembly = new AssemblyRuntime("test", design);
        var mechanics = new Mechanics(assembly, pose, new Terrain());
        var start = mechanics.World(pose, load.Id);
        var place = new MechanicalCommand(load.Id, MechanicalAction.Place);
        Obstacle obstacle = new(new(start.X, start.Y), .1, .1, BaseZ: .65);
        Check.That(mechanics.Request(place, pose, true, [obstacle]) != null &&
            mechanics.Request(place, pose, true, []) == null, "Check the entire path down before placing.");

        mechanics.Advance(500_000, pose, _ => false, []);
        Check.That(mechanics.World(pose, load.Id) == start && mechanics.Requests["winch"] > 0,
            "Loss of supply must hold the load, preserving the job.");
        mechanics.Advance(1_000_000, pose, _ => true, []);
        var mid = mechanics.World(pose, load.Id);
        Check.That(mid.Z < start.Z && assembly.Design.OnBoard(load.Id), "Cargo stays mounted while lowering.");

        var resumed = new AssemblyRuntime("test", design);
        var operation = new Mechanics(resumed, pose, new Terrain());
        resumed.Design = Scenario.Read<AssemblyDesign>(Scenario.Write(assembly.Design));
        operation.Restore(Scenario.Read<MechanicalState>(Scenario.Write(mechanics.Capture())));
        long remaining = operation.LimitInterval(10_000_000, pose, _ => true, []);
        operation.Advance(remaining, pose, _ => true, []);
        var end = operation.World(new(new(90, 80), 0), load.Id);
        Check.That(remaining == 1_400_000 && !operation.RequiresStop && !resumed.Design.OnBoard(load.Id)
            && Math.Abs(end.Z - load.Profile.HeightM / 2) < 1e-9 && end.X == start.X && end.Y == start.Y
            && end.Yaw == start.Yaw && design.MassKg("hull") - resumed.Design.MassKg("hull") == load.Profile.MassKg,
            "Resume remaining travel only, then release once at the world pose, removing exactly the carried mass.");
    }

    private static void CheckTurnEnvelope()
    {
        var design = AssemblyDesign.Standard();
        var hull = design.Root;
        var ports = hull.Profile.Ports.Select(p => p.Id == "deck" ? p with { MaxSizeM = 1.2 } : p).ToArray();
        var joint = PartTemplates.Create(PartKind.Joint);
        var drive = new Part("yaw", joint with { Joint = joint.Joint! with { Rate = 16 } }, "hull", "deck", default);
        design = design with
        {
            Parts = [.. design.Parts.Where(p => p.Id is not ("hull" or "payload")),
                hull with { Profile = hull.Profile with { Ports = ports } }, drive,
                design.Get("payload") with { Parent = drive.Id, Mount = "top" }],
            Connections = [.. design.Connections, new("controller", "bus", drive.Id, "bus", Service.Control),
                new("battery", "out", drive.Id, "in", Service.Power)]
        };
        design.Validate();
        var pose = new Pose(new(80, 80), 0);
        var mechanics = new Mechanics(new("test", design), pose, new Terrain());
        // The 1 m square fits at both ends of this 98 ms turn, but needs √2 m at 45°.
        var turn = new MechanicalCommand(drive.Id, MechanicalAction.Move, Math.PI / 2);
        Check.That(mechanics.Request(turn, pose, true, []) != null && mechanics.Requests.Count == 0 &&
            mechanics.Request(turn with { Target = .1 }, pose, true, []) == null,
            "Reject a turn crossing an ancestor mount limit before allocating power, but allow a short legal arc.");
    }
}
