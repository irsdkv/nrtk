using System.Text.Json;

namespace Nrtk;

static class FieldCatalogChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var supplied = Scenario.Read<Catalog>(Read("catalog.json"));
        var full = FieldCatalog.Extend(supplied);
        var ids = full.Builds.Select(b => (b.Id, b.Version)).ToHashSet();
        Check.That(ids.Count == supplied.Builds.Length + FieldCatalog.All.Count &&
            supplied.Builds.SequenceEqual(full.Builds.Take(supplied.Builds.Length)),
            "Workshop extension preserves original examples and distinct version keys.");
        var examples = Scenario.Read<Scenario>(Read("pass.json"));
        var profiles = new Dictionary<string, string>();
        foreach (var group in FieldCatalog.All.GroupBy(p => (p.SourceId, p.Version)))
        {
            Check.That(group.Count() == 1 || group.All(p => !string.IsNullOrWhiteSpace(p.Variant))
                && group.DistinctBy(p => p.Variant).Count() == group.Count(), $"Ambiguous variant: {group.Key}");
            foreach (var p in group)
            {
                Check.That(FieldCatalog.Find(p.BuildId, p.Version) == p &&
                    !new[] { p.SourceId, p.Name, p.Original, p.Country, p.Basis, p.Role }.Any(string.IsNullOrWhiteSpace),
                    $"Missing catalog identity: {p.BuildId}");
                var build = full.Get(p.BuildId, p.Version);
                var mechanics = Scenario.Write(build with
                {
                    Id = "", Origin = null, Appearance = null,
                    Design = build.Design with
                    {
                        Parts = [.. build.Design.Parts.Select(part => part with
                        {
                            Profile = part.Profile with { Name = "", Skin = "" }
                        })]
                    }
                });
                // Equivalent source examples can legitimately share a game class.
                if (!profiles.TryAdd(mechanics, p.Name))
                    Console.WriteLine($"Shared game profile: {p.Name} and {profiles[mechanics]}.");
                Exercise(p, build, examples);
            }
        }

        // Exercise the common builders independently of the particular editions supplied.
        FieldPreset carrier = new("chassis", "Образец", "A / B", "База", "Перевозка", "Игровой пример",
            FrameKind.Tracks, KitKind.Carrier, 2, 1.4, 65, 20, 3, 200, 190, [SensorChannel.Visual]);
        var frame = FieldCatalog.Create(carrier);
        var rack = frame.Design.Get("cradle");
        Check.That(frame.Origin!.Countries.SequenceEqual(["A", "B"]) &&
            frame.Design.PortOf(rack.Id, "top").MaxKg >= carrier.CapacityKg &&
            frame.Design.Linked("controller", rack.Id, Service.Control), "A carrier has a usable connected mount.");
        Release(examples, frame, FieldCatalog.Create(carrier with
        {
            Name = "Разведчик", Frame = FrameKind.Copter, Kit = KitKind.Scout,
            LengthM = .4, WidthM = .4, MassKg = 1.5, CapacityKg = .5, SpeedMps = 8
        }));
        var personal = frame with { Id = "Своя сборка", Version = 2, Appearance = null };
        var edited = new Catalog(2, [frame]).Publish(personal).Get(personal.Id, 2);
        Check.That(edited.Origin == frame.Origin && edited.Appearance == null &&
            Scenario.Write(edited.Design) == Scenario.Write(frame.Design), "Copies retain provenance without depending on a skin.");

        foreach (var kit in Enum.GetValues<KitKind>())
        {
            bool hasPayload = kit is KitKind.Direct or KitKind.Area or KitKind.Drop or KitKind.Engineer;
            var p = carrier with { Kit = kit, Charges = hasPayload ? 3 : 0,
                Channels = kit == KitKind.Jammer ? [] : [SensorChannel.Visual] };
            Exercise(p, FieldCatalog.Create(p), examples);
        }
        foreach (var kind in new[] { FrameKind.Copter, FrameKind.Wing, FrameKind.Vtol, FrameKind.Helicopter })
        {
            var p = carrier with { Frame = kind, WidthM = .45, LengthM = .33, MassKg = .6, SpeedMps = 10,
                Kit = KitKind.Scout, CapacityKg = 0, Channels = [SensorChannel.Visual, SensorChannel.Rangefinder] };
            Exercise(p, FieldCatalog.Create(p), examples);
        }
        foreach (var fix in Enum.GetValues<RadioFix>())
        {
            var p = carrier with { Frame = FrameKind.Mast, Kit = KitKind.Detector, SpeedMps = 0, RadioFix = fix,
                Channels = [SensorChannel.Radio], Minutes = 360, CapacityKg = 0 };
            var sensor = FieldCatalog.Create(p);
            Exercise(p, sensor, examples);
            var watch = new BattleUnit("A", examples.Vehicles[0], sensor, new Terrain());
            long second = 1_000_000;
            var idle = watch.Allocate();
            idle.Consume(5 * 3600 * second, 0);
            long sampleCost = 5 * 3600 * sensor.Assembly.SampleUj;
            Check.That(watch.Equipment.EnergyUj - sampleCost == sensor.Assembly.Battery.CapacityUj / 6,
                "A six-hour receiver has one hour of reserve after five hours of independent sampling.");
            Check.That((sensor.Sensors[0].Automatic!.Locate > 0) == (fix != RadioFix.None) &&
                sensor.Sensors[0].BearingOnly == (fix != RadioFix.Area), "Automatic detection does not invent a fix.");
        }
    }

    private static void Release(Scenario example, Build carrier, Build child)
    {
        var parent = example.Vehicles[0] with { BuildId = carrier.Id, Start = new(new(25, 80), 0) };
        var top = carrier.Design.PortOf("cradle", "top");
        var pilot = example.Actors[0] with
        {
            Actor = "Пилот", Vehicle = "Борт", Local = true, CanUsePayload = false,
            CruiseAltitudeM = 8, Flight = new(AirMode.Hover, 4, 1, LaunchAction.Release)
        };
        var mount = new LaunchMount(parent.Vehicle, carrier.Design.MountPose("cradle", "top"),
            top.MaxKg, top.MaxSizeM);
        var setup = example with
        {
            DurationUs = 2_500_000,
            Actors = [.. example.Actors.Select(a => a with { CanDrive = false, CanUsePayload = false }), pilot],
            Vehicles = [parent, example.Vehicles[1] with { BuildId = carrier.Id },
                new(pilot.Vehicle, child.Id, child.Version, parent.Start) { Mount = mount }],
            Goals = [example.Goals[0] with { Vehicles = [pilot.Vehicle] }, example.Goals[1]]
        };
        using var episode = Episode.Load(Scenario.Write(new Catalog(2, [carrier, child])), Scenario.Write(setup));
        episode.RunToEnd();
        Check.That(episode.Machines.Single(m => m.Vehicle == pilot.Vehicle).Flight is { Carrier: null, Mode: AirMode.Hover }
            && episode.Events.Any(e => e.Kind == "release"), "The mounted aircraft must detach and fly on its own.");
    }

    private static void Exercise(FieldPreset p, Build build, Scenario example)
    {
        build.Validate();
        var design = build.Design;
        var first = example.Vehicles[0] with { BuildId = build.Id, Version = build.Version, Start = new(new(25, 80), 0) };
        var terrain = new Terrain(example.Map);
        var unit = new BattleUnit(example.Actors[0].Side, first, build, terrain);
        var power = unit.Allocate(true);
        bool Online(FunctionKind f) => unit.Unavailable(f, power) == null;
        Check.That(Online(FunctionKind.Radio) && Online(FunctionKind.Controller) &&
            Online(FunctionKind.Drive) == (p.SpeedMps > 0) &&
            Online(FunctionKind.Payload) == (p.Charges > 0) && unit.HasPayload == (p.Charges > 0) &&
            Online(FunctionKind.Camera) == (p.Channels.Length > 0) &&
            (p.Channels.Length == 0 || build.Sensors.Select(s => s.Channel).SequenceEqual(p.Channels)),
            $"{p.Name}: only declared functions are installed, connected and powered.");
        Check.That(design.Parts.Any(part => part.Profile.Suppression != null && power.HasPower(part.Id))
            == (p.Kit is KitKind.Combined or KitKind.Jammer), $"{p.Name}: suppression requires a live module.");
        double cargo = design.Parts.Where(part => part.Cargo && design.OnBoard(part.Id)).Sum(part => part.Profile.MassKg);
        Check.That(Math.Abs(unit.Mass - cargo - p.MassKg) < 1e-6 &&
            Math.Abs(design.CapacityKg - design.LoadKg + cargo - p.CapacityKg) < 1e-6 &&
            design.Parts.Any(part => design.Towed(part.Id)) == (p.Kit == KitKind.Tow) &&
            (cargo > 0) == (p.Kit is KitKind.Cargo or KitKind.Rescue), $"{p.Name}: load and trailer mass.");
        if (build.Flight is { } flight)
        {
            var mode = flight.Hover == null ? AirMode.Wing : AirMode.Hover;
            double speed = flight.MinSpeed(mode, unit.Load);
            Check.That(Flight.Ascend(unit, mode, speed, 1, power.DriveWatts).Climb > 0 &&
                (mode == AirMode.Hover ? build.Launch?.Vertical == true : build.Launch?.Runway?.Limit >= speed),
                $"{p.Name}: no viable launch with the installed power source.");
        }
        else if (p.SpeedMps > 0)
        {
            var step = GroundMotion.Propose(first.Start, new(40, 80), terrain, build.Drive, power.DriveWatts,
                100_000, design);
            Check.That(step.Pose.Position.X > first.Start.Position.X, $"{p.Name}: unable to drive.");
        }

        var scenario = example with
        {
            Vehicles = [first, example.Vehicles[1] with { BuildId = build.Id, Version = build.Version }],
            Actors = [.. example.Actors.Select(a => a with { CanDrive = false, CanUsePayload = false, Local = true })],
            Goals = [.. example.Goals.Select(g => g with { Function = FunctionKind.Controller })], DurationUs = 2_000_000
        };
        using var session = Episode.Load(Scenario.Write(new Catalog(2, [build, build with { Id = "Unused" }])),
            Scenario.Write(scenario));
        session.Advance(1);
        var state = session.Snapshot();
        using var document = JsonDocument.Parse(state);
        var installed = document.RootElement.GetProperty("Catalog").GetProperty("Builds").EnumerateArray().Single();
        using var resumed = Episode.Resume(state);
        session.RunToEnd();
        resumed.RunToEnd();
        Check.That(installed.GetProperty("Id").GetString() == p.BuildId &&
            installed.GetProperty("Origin").GetProperty("SourceId").GetString() == p.SourceId &&
            resumed.Machines.Select(m => m.Vehicle).SequenceEqual(scenario.Vehicles.Select(v => v.Vehicle)) &&
            resumed.Snapshot() == session.Snapshot(), $"{p.Name}: a shared version must keep both named instances and resume exactly.");
    }
}
