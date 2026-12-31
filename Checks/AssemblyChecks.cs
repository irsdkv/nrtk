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
        var catalog = Scenario.Read<Catalog>(json);
        CheckWorkshop(catalog.Get("Гранит", 1));
        var build = catalog.Builds[0] with { Design = design };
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

        var cycle = design with
        {
            Parts = [.. design.Parts.Select(p => p.Id == "camera"
                ? p with { Parent = p.Id, Mount = "rail" } : p)]
        };
        Reject(() => cycle.OnBoard("camera"), "Цикл");
        Reject(() => cycle.Towed("camera"), "Цикл");
        Reject(() => cycle.InCargo("camera"), "Цикл");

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

    static void CheckWorkshop(Build original)
    {
        string saved = Scenario.Write(original);
        var design = original.Design;
        var before = WorkshopAssessment.Inspect(original);
        var fitted = original with { Design = design.Move("generator", "hull", "deck", default) };
        var trial = WorkshopAssessment.Inspect(fitted);
        Check.That(before is { MassKg: 30, FreeKg: 10, Problem: null } &&
            trial is { MassKg: 38, FreeKg: 2, Problem: null } && !trial.LostFrom(design).Any() &&
            !trial.Sources.Single(s => s.Id == "generator").Running && !trial.Supplied.Contains("generator"),
            "The deck carries the generator but does not connect it.");
        var wired = WorkshopAssessment.ProposeLink(fitted, "generator", "battery", Service.Power);
        var connected = WorkshopAssessment.Inspect(wired);
        Check.That(connected.Problem == null && connected.Sources.Single(s => s.Id == "generator").Running &&
            wired.Design.Connections.Except(fitted.Design.Connections).Single() ==
                new Connection("generator", "out", "battery", "in", Service.Power) &&
            !fitted.Design.Linked("generator", "battery", Service.Power),
            "Only an explicit power link starts the generator, without mutating the trial.");
        var empty = PowerProfile.Standard(PartKind.Generator, wired.Assembly) with { FuelMl = 0 };
        var dry = wired with { Design = wired.Design with
        {
            Parts = wired.Design.Parts.Select(p => p.Id == "generator"
                ? p with { Profile = p.Profile with { Power = empty } } : p).ToArray(),
            Connections = wired.Design.Connections.Select(c => c.From == "generator"
                ? c with { Efficiency = .8 } : c).ToArray()
        } };
        var stopped = WorkshopAssessment.Inspect(dry);
        Check.That(!stopped.LostFrom(wired.Design).Any() && !stopped.Sources.Single(s => s.Id == "generator").Running,
            "Changing the line efficiency keeps its endpoints. A connected but empty generator is stopped.");
        var detached = wired with { Design = wired.Design.Move("generator", null, null, new(0, 2, .3)) };
        Check.That(WorkshopAssessment.Inspect(detached).LostFrom(wired.Design).Single() == wired.Design.Connections[^1],
            "Detaching the generator loses its breakaway wire.");
        Reject(() => WorkshopAssessment.ProposeLink(fitted, "battery", "generator", Service.Power), "совместим");
        Reject(() => WorkshopAssessment.ProposeLink(fitted, "generator", "camera", Service.Power), "предел");

        foreach (var (service, reason) in new[] { (Service.Power, "Нет питания"),
            (Service.Data, "Нет канала данных камеры"), (Service.Control, "Нет канала управления") })
        {
            var cut = design.Connections.Single(c => c.Service == service &&
                (service == Service.Data ? c.From == "camera" : c.To == "camera"));
            var broken = original with { Design = design.Cut(cut) };
            var report = WorkshopAssessment.Inspect(broken);
            Check.That(report.Functions.Single(d => d.Part == "camera").Problem == reason &&
                report.Functions.Single(d => d.Part == "drive").Problem == null &&
                report.LostFrom(design).Single() == cut,
                $"Cutting {service} must identify the failed camera dependency and leave traction intact.");
            var restored = WorkshopAssessment.ProposeLink(broken, cut.From, cut.To, cut.Service);
            Check.That(WorkshopAssessment.Inspect(restored).Functions.Single(d => d.Part == "camera").Problem == null,
                $"Repairing {service} must restore the actual camera function.");
        }
        var oneWay = design.Cut(design.Connections.Single(c => c.To == "radio" && c.Service == Service.Data));
        Check.That(WorkshopAssessment.Inspect(original with { Design = oneWay }).Functions
            .Single(d => d.Part == "radio").Problem == "Нет канала данных для телеметрии",
            "An intact command path cannot replace the separate telemetry path.");
        var cargo = original with { Design = design.Move("camera", "hull", "spare", default, cargo: true) };
        Check.That(WorkshopAssessment.Inspect(cargo).Functions.Single(d => d.Part == "camera").Problem != null,
            "Wiring a stowed camera does not make it operational.");
        var incomplete = original with { Sensors = [new(SensorChannel.Visual, Part: "missing")] };
        var invalid = WorkshopAssessment.Inspect(incomplete);
        Check.That(invalid.Problem?.Contains("привязку каналов") == true && invalid.Functions.Length == 0 &&
            invalid.MassKg == 30 && saved == Scenario.Write(original),
            "Incomplete drafts retain their mass and actionable validation issue without fabricated readiness or edits.");
    }

    static void Reject(Action change, string reason)
    {
        try { change(); }
        catch (ArgumentException ex) when (ex.Message.Contains(reason)) { return; }
        throw new InvalidOperationException($"Expected rejection: {reason}.");
    }
}
