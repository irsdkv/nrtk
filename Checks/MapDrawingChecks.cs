namespace Nrtk;

static class MapDrawingChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = Scenario.Read<Catalog>(Read("catalog.json"));
        var basis = catalog.Get("Гранит", 1);
        CheckEquipmentKinds(basis, catalog);
        var root = basis.Design.Root;
        var build = basis with
        {
            Design = basis.Design with
            {
                Parts = [.. basis.Design.Parts.Select(p => p == root
                    ? p with { Profile = p.Profile with { Skin = "#123456" } } : p)],
                Connections = [.. basis.Design.Connections.Select((c, i) => i == 0 ? c with { Line = "test-wire" } : c)]
            }
        };
        var setup = scenario with
        {
            Actors = [.. scenario.Actors.Select(a => a with { Local = true, CanDrive = false, CanUsePayload = false })]
        };
        string profiles = Scenario.Write(new Catalog(2, [build]));
        string actor = setup.Actors[0].Actor, vehicle = setup.Actors[0].Vehicle, enemy = setup.Actors[1].Vehicle;
        using var run = Episode.Load(profiles, Scenario.Write(setup));
        var before = run.Snapshot();
        var known = run.KnownMapDrawing(actor, vehicle)!;
        var world = run.ResearchMapDrawing(vehicle);
        Check.That(known.Parts.Single(p => p.Kind == PartKind.Platform).Skin == "#123456" &&
            ReferenceEquals(known, run.KnownMapDrawing(actor, vehicle)) &&
            ReferenceEquals(world, run.ResearchMapDrawing(vehicle)) && run.KnownMapDrawing(actor, enemy) == null &&
            run.Snapshot() == before,
            "Drawing uses the episode's exact pinned model, stays cached and never changes model state or exposes an enemy.");
        string visible = Scenario.Write(known);
        Check.That(!visible.Contains("Power") && !visible.Contains("Resistance") && !visible.Contains("Energy") &&
            !visible.Contains("BytesPerSecond") && !visible.Contains("SampleUj") && !visible.Contains("Connections"),
            "A visual projection contains no resource, resistance, service-link or sensor-range configuration.");

        run.CutLine(vehicle, "test-wire");
        Check.That(!ReferenceEquals(world, run.ResearchMapDrawing(vehicle)) &&
            ReferenceEquals(known, run.KnownMapDrawing(actor, vehicle)) &&
            Scenario.Write(known) == visible,
            "A live installation change refreshes researcher geometry while the actor retains the mission-start silhouette.");
        using var resumed = Episode.Resume(run.Snapshot());
        Check.That(Scenario.Write(resumed.KnownMapDrawing(actor, vehicle)!) == visible &&
            resumed.KnownMapDrawing(actor, enemy) == null,
            "Existing saves reconstruct the frozen initial model without looking up today's App catalogue or hidden truth.");

        using var denied = Episode.Load(profiles, Scenario.Write(setup with
        {
            Actors = [setup.Actors[0] with { Feeds = [new(vehicle, Telemetry: false)] }, setup.Actors[1]]
        }));
        Check.That(denied.KnownMapDrawing(actor, vehicle) == null,
            "A configured friendly source without delivered telemetry does not disclose its model.");
        using var player = Episode.Load(profiles, Scenario.Write(setup with { PlayerSide = setup.Actors[0].Side }));
        Check.That(player.KnownMapDrawing(actor, vehicle) != null, "A player can draw an actually delivered friendly source.");
        try
        {
            player.ResearchMapDrawing(vehicle);
            throw new Exception("A player accessed the current researcher drawing.");
        }
        catch (InvalidOperationException) { }
        try
        {
            player.KnownMapDrawing(setup.Actors[1].Actor, enemy);
            throw new Exception("A player read another side's initial visual information.");
        }
        catch (InvalidOperationException) { }
    }

    private static void CheckEquipmentKinds(Build basis, Catalog catalog)
    {
        Build Field(string id) => FieldCatalog.Create(FieldCatalog.All.First(p => p.SourceId == id));
        foreach (var build in FieldCatalog.All.Select(FieldCatalog.Create).Concat(catalog.Builds))
            Check.That(MapDrawing.From(build).Id == build.Id,
                "Every prepared catalog build uses the same pure visual projection.");
        Check.That(MapDrawing.From(basis).PayloadKinds == MapPayloadKind.Point &&
            MapDrawing.From(Field("air-vt40")).PayloadKinds == (MapPayloadKind.SingleUse | MapPayloadKind.Point) &&
            MapDrawing.From(Field("air-vampire")).PayloadKinds == (MapPayloadKind.Drop | MapPayloadKind.Area) &&
            MapDrawing.From(FieldCatalog.Create(FieldCatalog.All.First(p => p.Kit == KitKind.Engineer))).PayloadKinds == MapPayloadKind.Clearance &&
            MapDrawing.From(catalog.Get("Свет", 1)).PayloadKinds == MapPayloadKind.Light,
            "Typed presentation distinguishes ordinary fire, a consumed aircraft, a dropped item, clearance and light without resource claims.");
        foreach (var b in new[] { basis, Field("air-vampire"), Field("air-vt40") })
        {
            var drawing = MapDrawing.From(b);
            Check.That(drawing.Parts.Aggregate(MapPayloadKind.None, (k, p) => k | p.PayloadKinds) == drawing.PayloadKinds &&
                drawing.Parts.All(p => p.JointAxis == b.Design.Get(p.Id).Profile.Joint?.Axis &&
                    p.JointOffset == b.Design.Get(p.Id).Offset && p.LaunchCradle == b.Design.Get(p.Id).Profile.LaunchCradle),
                "A part carries only its actual visual joint/cradle facts and its own typed installed payload, preserving aggregate roles.");
        }
        var light = catalog.Get("Свет", 1);
        var screen = light with { Effect = light.Effect with { Impact = light.Effect.Impact with
            { Zone = new(8_000_000, 0, .3) } } };
        Check.That(MapDrawing.From(screen).PayloadKinds == MapPayloadKind.Obscurant,
            "An edited effect changes the visual role without inheriting the original source or appearance.");
        var cargo = basis with { Design = basis.Design with { Parts = [.. basis.Design.Parts.Select(p =>
            p.Profile.Functions.Any(f => f is FunctionKind.Payload or FunctionKind.Camera)
                ? p with { Cargo = true } : p)] } };
        Check.That(MapDrawing.From(cargo).PayloadKinds == MapPayloadKind.None && MapDrawing.From(cargo).Channels.Length == 0 &&
            MapDrawing.From(Field("sensor-pitbull-101")).Channels.Length == 0,
            "Carried tools and a pure jammer's legacy dummy channel never become installed weapons or observation sources.");
        var looseCamera = basis with { Design = basis.Design with { Parts = [.. basis.Design.Parts.Select(p =>
            p.Profile.Functions.Contains(FunctionKind.Camera) ? p with { Parent = null, Mount = null } : p)] } };
        Check.That(MapDrawing.From(looseCamera).Channels.Contains(SensorChannel.Visual),
            "A legitimate loose sensor position remains visible under the same positional rule as sampling.");
    }
}
