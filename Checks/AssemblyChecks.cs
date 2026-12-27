namespace Nrtk;

static class AssemblyChecks
{
    public static void Run()
    {
        var design = AssemblyDesign.Standard();
        design.Validate();
        var origin = design.Root.Local;
        foreach (var offset in new[] { origin with { X = 2 }, origin with { Y = -1 }, origin with { Yaw = .4 } })
            Reject(() => design.Move(design.Root.Id, null, null, offset), "сценарий");
        design.Move(design.Root.Id, null, null, origin with { Z = .46 }).Validate();
        string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json"));
        var build = Scenario.Read<Catalog>(json).Builds[0] with { Design = design };
        var a = AssemblyRuntime.Create("a", build);
        var b = AssemblyRuntime.Create("b", build);
        a.Design.Get("camera").Profile.Ports[0] = a.Design.PortOf("camera", "in");
        Check.That(b.Design.Get("camera").Profile.Ports[0] == b.Design.PortOf("camera", "rail") &&
            design.Get("camera").Profile.Ports[0].Mode == "rail", "Instances and catalog must not alias nested profiles.");
        var moved = design.Move("camera", "hull", "spare", default);
        Check.That(moved.PoseOf("camera") != design.PoseOf("camera") &&
            moved.Linked("camera", "controller", Service.Data) &&
            !moved.Linked("camera", "controller", Service.Control),
            "Moving to a compatible socket must preserve independent bus directions.");
        Reject(() => moved.Move("camera", "hull", "battery", default), "несовместим");
        Reject(() => moved.Move("camera", "hull", "radio", default), "занято");

        var box = new Part("box", PartTemplates.Create(PartKind.Module), "hull", "deck", default, Cargo: true);
        var loaded = (design with { Parts = [.. design.Parts, box] }).Move("camera", "box", "top", default);
        Check.That(loaded.MassKg("hull") == 31 && loaded.MassKg("box") == 2 &&
            !loaded.Installed("camera") && !loaded.Linked("battery", "camera", Service.Power),
            "Nested cargo adds physical mass once, without granting operation or power.");
        Reject(() => (loaded with { CapacityKg = 10 }).Validate(), "нагрузка всей");
        Reject(() => loaded.Move("box", "box", "top", default), "Цикл");

        // A tiny positive load still exceeds an even smaller stated capacity.
        var tiny = new Part("dust", box.Profile with { MassKg = 1e-7 }, "hull", "deck", default);
        var minimal = new AssemblyDesign([design.Root, tiny], [], ["hull"], 12, 1e-9);
        Reject(() => minimal.Validate(), "нагрузка всей");

        var camera = design.Get("camera");
        var plug = camera.Profile.Ports[0] with { Services = [Service.Mount, Service.Data], BytesPerSecond = 50 };
        var feed = new Port("feed", "rail", [Service.Data], PortDirection.Out, default, BytesPerSecond: 50);
        var composite = design with
        {
            Parts = design.Parts.Select(p => p == camera ? p with
            {
                Profile = p.Profile with { Ports = [plug, .. p.Profile.Ports.Skip(1)] }
            } : p == design.Root ? p with
            {
                Profile = p.Profile with { Ports = [.. p.Profile.Ports, feed] }
            } : p).ToArray(),
            Connections = [.. design.Connections, new("hull", "feed", "camera", "rail", Service.Data, false)]
        };
        composite.Validate();
        var relocated = composite.Move("camera", "hull", "spare", default);
        Check.That(!relocated.Linked("hull", "camera", Service.Data) &&
            relocated.Linked("camera", "controller", Service.Data),
            "A new mount cannot inherit the old plug's service or cut the separate data bus.");
    }

    static void Reject(Action change, string reason)
    {
        try { change(); }
        catch (ArgumentException ex) when (ex.Message.Contains(reason)) { return; }
        throw new InvalidOperationException($"Expected rejection: {reason}.");
    }
}
