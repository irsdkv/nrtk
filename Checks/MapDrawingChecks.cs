namespace Nrtk;

static class MapDrawingChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = Scenario.Read<Catalog>(Read("catalog.json"));
        var basis = catalog.Get("Гранит", 1);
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
}
