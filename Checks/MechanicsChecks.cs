namespace Nrtk;

static class MechanicsChecks
{
    public static void Run()
    {
        CheckTurnEnvelope();
        CheckLoosePlacement();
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

    private static void CheckLoosePlacement()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = Scenario.Read<Catalog>(Read("catalog.json"));
        var build = catalog.Get("Гранит", 1);
        var a = scenario.Vehicles[0] with { Start = new(new(50, 80), 0) };
        var b = scenario.Vehicles[1] with { Start = new(new(50, 84), Math.PI) };
        void Reject(Scenario setup, Build first, string reason)
        {
            try { using var unused = Episode.Load(Scenario.Write(new Catalog(2, [first])), Scenario.Write(setup)); }
            catch (InvalidDataException ex) when (ex.Message.Contains("размещение машины")) { return; }
            throw new Exception(reason);
        }

        // Both generators occupy (50, 82). Neither touches a platform.
        Reject(scenario with { Vehicles = [a, b] }, build, "Overlapping loose parts from two vehicles.");
        var box = new Part("box", PartTemplates.Create(PartKind.Cargo), null, null, new(0, 2, .2));
        Build WithParts(params Part[] parts) => build with
            { Design = build.Design with { Parts = [.. build.Design.Parts, .. parts] } };
        Reject(scenario, WithParts(box), "Overlapping loose roots on one vehicle.");

        // A cable to the camera does not turn the generator into a mounted part.
        var connected = catalog.Get("Гранит", 2);
        Reject(scenario with
        {
            Vehicles = [a with { Version = 2, Start = new(new(50, 80), Math.PI / 2) }, scenario.Vehicles[1] with { Version = 2 }],
            Sites = [new("Завал", SiteKind.Rubble, new(new(46.6, 80), .1, 1))]
        }, connected, "Check the connected generator at its rotated world position.");

        // A box touches the top of the generator. Two parts in one loose assembly
        // share their mounting volume, as installed parts on the carrier can.
        var frame = PartTemplates.Create(PartKind.Winch);
        var loose = new Part("frame", frame with
            { Ports = frame.Ports.Select(p => p.Id == "hook" ? p with { Slots = 2 } : p).ToArray() },
            null, null, new(0, 6, 1));
        var child = box with { Id = "left", Parent = loose.Id, Mount = "hook", Local = default };
        Reject(scenario, WithParts(loose, child, box with { Local = new(0, 5.3, .65) }),
            "The box intersects only the child hanging from the loose frame.");
        var legal = WithParts(box with { Local = new(0, 2, .8) }, loose, child, child with { Id = "right" });
        using var placed = Episode.Load(Scenario.Write(new Catalog(2, [legal])), Scenario.Write(scenario));
        Check.That(placed.Loose(a.Vehicle).Length == 5, "Preserve all the loose bodies at legal contacts.");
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
