namespace Nrtk;

static class LaunchChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var ground = Scenario.Read<Catalog>(Read("catalog.json")).Builds[0];
        var template = Scenario.Read<Scenario>(Read("pass.json"));
        StartRun profile = new(100, 2, 1, 10);
        var carrier = ground with { Design = ground.Design with { CapacityKg = 50 } };
        var air = ground with
        {
            Id = "Аппарат", Flight = FlightProfile.Heavy, Launch = new(true, profile, true, true),
            Design = ground.Design with { Parts = ground.Design.Parts.Where(p => p.Parent != null ||
                p.Id == ground.Design.Root.Id).ToArray() }
        };
        SharedDrive(template, carrier, air);
        Episode Start(Build aircraft, LaunchAction action, double obstacleX = 140, double? netZ = null, long? cut = null,
            FieldSite? hazard = null)
        {
            var actor = template.Actors[0] with { CanUsePayload = false, Local = true };
            var child = actor with
            {
                Actor = "Пилот", Vehicle = "Борт", Destination = new(60, 80),
                Flight = new(action == LaunchAction.Runway ? AirMode.Wing : AirMode.Hover, 4, 1, action)
            };
            LaunchMount? mount = action == LaunchAction.Guide ? new(actor.Vehicle, new(0, 0, 2), 35, 3, profile, 4) : null;
            var input = template with
            {
                DurationUs = 3_300_000,
                Sites = hazard != null ? [hazard] :
                    netZ is double z ? [new("net", SiteKind.Net, new(new(20, 80), 1, .2, BaseZ: z))] : [],
                Actors = [actor with { CanDrive = false }, template.Actors[1] with { CanDrive = false, CanUsePayload = false }, child],
                Vehicles = [template.Vehicles[0] with { Start = new(new(mount == null ? 10 : 20, 80), 0) },
                    template.Vehicles[1] with { Start = new(new(obstacleX, 80), 0) },
                    new(child.Vehicle, aircraft.Id, aircraft.Version, new(new(20, 80), 0)) { Mount = mount }],
                Goals = [template.Goals[0] with { Vehicles = [child.Vehicle] }, template.Goals[1]]
            };
            return Episode.Load(Scenario.Write(new Catalog(2, [carrier, aircraft])), Scenario.Write(input), cut);
        }

        // A 1 W controller and three 0.1 J samples exhaust this battery at the guide exit.
        var weak = air with
        {
            Assembly = air.Assembly with { Battery = new(3_300_000, 510), SampleUj = 100_000 },
            Design = air.Design with { Parts = air.Design.Parts.Select(p => p.Id != "controller" ? p :
                p with { Profile = p.Profile with { Power = new(DemandWatts: 1) } }).ToArray() }
        };
        var guided = Start(weak, LaunchAction.Guide);
        guided.Advance(2);
        Check.That(guided.Machines[2].Flight?.Active == LaunchAction.Guide &&
            Math.Abs(guided.Machines[2].Pose.Position.X - 21) < 1e-8, "Save mid-run, one metre along the guide.");
        var pilot = guided.Scenario.Actors[2];
        var cancel = pilot with { Flight = pilot.Flight! with { Launch = LaunchAction.Cancel } };
        Check.That(Operators.Decide(cancel, guided.View(pilot.Actor)).Request is
            { Function: FunctionKind.Drive, Flight.Launch: LaunchAction.Cancel },
            "An active guide in a delivered reading permits an explicit cancellation.");
        var continued = Episode.Resume(guided.Snapshot());
        guided.RunToEnd();
        continued.RunToEnd();
        var powered = Start(air, LaunchAction.Guide);
        powered.RunToEnd();
        Check.That(guided.Snapshot() == continued.Snapshot() &&
            guided.Events.Single(e => e.Kind == "release").TimeUs == 3_000_000 &&
            guided.Events.Any(e => e.Kind == "depleted" && e.Source == "Борт" && e.TimeUs == 3_000_000) &&
            guided.Machines[2].Flight?.Carrier == null && guided.Machines[2].Z < 2 && powered.Machines[2].Z > 2 &&
            guided.Machines[0].EnergyUj == carrier.Assembly.Battery.CapacityUj -
                3_300_000 * carrier.Drive.IdleWatts - 4 * carrier.Assembly.SampleUj - 200_000_000,
            "Charge the carrier once. Its supply cannot lift a released aircraft after simultaneous depletion.");

        var vertical = Start(air, LaunchAction.Vertical);
        vertical.Advance(1);
        Check.That(vertical.Machines[2].Flight is { Active: LaunchAction.Vertical, Mode: null } &&
            vertical.Machines[2].Z == 0 && !vertical.Events.Any(e => e.Kind == "launch"),
            "Command acceptance on support is not a completed takeoff.");
        var lifting = Episode.Resume(vertical.Snapshot());
        lifting.Advance(.000001);
        Check.That(lifting.Machines[2].Flight?.Mode == AirMode.Hover && lifting.Machines[2].Z == 1e-6 &&
            lifting.Events.Single(e => e.Kind == "launch").TimeUs == 1_000_001 &&
            lifting.Machines[2].EnergyUj < vertical.Machines[2].EnergyUj,
            "Lift on the first paid span after restore, without waiting for the next decision.");

        var covered = Start(air, LaunchAction.Vertical, netZ: 1.1);
        covered.Advance(1.1);
        Check.That(covered.Machines[2].Flight is { Mode: null, Active: LaunchAction.None } &&
            covered.Machines[2].Z < 1e-8 && covered.Events.Any(e => e.Kind == "contact") &&
            !covered.Events.Any(e => e.Kind == "launch" && e.Detail == "Вход в полёт") &&
            Math.Abs(vertical.Machines[2].EnergyUj - covered.Machines[2].EnergyUj - 100) <= 1,
            "A touching net blocks ascent. Pay only one microsecond of hover, never record flight.");

        covered.RunToEnd();
        Check.That(covered.Events.Count(e => e.Kind == "contact") == 1 &&
            covered.Machines[2].Flight is { Mode: null } && covered.Machines[2].Z < 1e-8,
            "A repeated request against the same net must not charge a second impact.");

        var gap = Start(air, LaunchAction.Vertical, netZ: 1.15);
        var cut = Start(air, LaunchAction.Vertical, netZ: 1.15, cut: 1_025_000);
        gap.Advance(1.1);
        cut.Advance(1.1);
        Check.That(gap.Machines[2].Flight?.Mode == AirMode.Hover && gap.Machines[2] == cut.Machines[2] &&
            gap.Events.Single(e => e.Kind == "launch").TimeUs == 1_000_001 &&
            gap.Events.Any(e => e.Kind == "contact" && e.TimeUs == 1_050_000),
            "An unrelated link event cannot decide whether lift preceded the overhead contact.");

        var pressed = gap.Machines[2];
        long pressedAt = gap.NowUs;
        gap.Advance(.9);
        Check.That(gap.NowUs == 2_000_000 && pressed.Guidance == new Point(60, 80) && gap.Machines[2].Z == pressed.Z &&
            pressed.EnergyUj - gap.Machines[2].EnergyUj == air.Assembly.SampleUj + 100 * (gap.NowUs - pressedAt),
            "A net holds the climb but preserves guidance. Pay only 100 W of hover during the actual blocked interval.");
        using var held = Episode.Resume(gap.Snapshot());
        gap.RunToEnd();
        held.RunToEnd();
        Check.That(gap.Snapshot() == held.Snapshot() && gap.Events.Count(e => e.Kind == "contact") == 1,
            "A checkpoint while held must not replay impact damage or forget the active order.");

        // At 1 m/s the top of the hull reaches the trigger just before the second decision.
        var trigger = new FieldSite("trip", SiteKind.Tripwire, new(new(20, 80), 1, .1, 1.55), new(0, 200_000));
        using var interrupted = Start(air, LaunchAction.Vertical, hazard: trigger);
        interrupted.Advance(2);
        long failure = interrupted.Events.Single(e => e.Kind == "hazard").TimeUs;
        Check.That(Math.Abs(failure - 1_950_000) <= 1 && interrupted.Machines[2].Flight is { Falling: true, Mode: null } &&
            interrupted.Machines[2].Guidance == new Point(60, 80),
            "The disabled airframe falls without forgetting its flight order.");
        using var savedFall = Episode.Resume(interrupted.Snapshot());
        interrupted.Advance(.06);
        double expected = (failure - 1_000_000) / 1e6 - .5 * 9.81 * .1 * .1;
        Check.That(interrupted.NowUs == failure + 100_000 &&
            interrupted.Events.Single(e => e.Kind == "effect.recovered").TimeUs == interrupted.NowUs &&
            interrupted.Machines[2].Flight is { Falling: false, Mode: AirMode.Hover } &&
            Math.Abs(interrupted.Machines[2].Z - expected) < 1e-8,
            "The recovered hover starts at its actual altitude exactly when the outage ends.");
        interrupted.RunToEnd();
        savedFall.RunToEnd();
        Check.That(interrupted.Snapshot() == savedFall.Snapshot(), "Resume the same fall and recover at the same instant.");

        var stalled = Start(air with { Assembly = air.Assembly with { Battery = new(1_000_000_000, 50) } },
            LaunchAction.Vertical);
        stalled.RunToEnd();
        Check.That(stalled.Machines[2].Z == 0 &&
            stalled.Machines[2].Flight is { Active: LaunchAction.Vertical, Mode: null } &&
            stalled.Machines[2].EnergyUj == 1_000_000_000 - 4 * air.Assembly.SampleUj - 50 * 2_300_000,
            "A live vertical start short of hover power must spend its share without losing support.");

        // Minimum wing speed coincides with the final paid camera sample.
        var dry = Start(air with
        {
            Assembly = air.Assembly with { Battery = new(200_400_000, 510) },
            Launch = air.Launch! with { Runway = profile with { Acceleration = 1.625 } }
        }, LaunchAction.Runway);
        dry.RunToEnd();
        Check.That(dry.Machines[2] is { EnergyUj: 0, Z: 0, Flight: { Mode: null, Active: LaunchAction.Runway } } &&
            Math.Abs(dry.Machines[2].Flight!.Speed - 2.95) < 1e-8 &&
            !dry.Events.Any(e => e.Kind is "launch" or "contact"),
            "A depleted aircraft coasts on the runway without inventing lift or an immediate crash.");

        var runway = Start(air, LaunchAction.Runway);
        var blocked = Start(air, LaunchAction.Runway, 24);
        runway.RunToEnd();
        blocked.RunToEnd();
        Check.That(runway.Machines[2].Z > 0 && blocked.Machines[2].Z == 0 &&
            blocked.Machines[2].Flight is { Mode: null, Active: LaunchAction.None, Outcome: not null } &&
            blocked.Machines[2].Pose.Position.X < 23,
            "An intervening body must interrupt the run before reaching the otherwise valid takeoff speed.");
    }

    private sealed class Pressure(bool pilot) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            Request? request = call.Id.Cycle switch
            {
                1 or 4 when !pilot => new(FunctionKind.Drive, new(30, 80)),
                2 when !pilot => new(FunctionKind.Drive, default) { Ground = GroundOrder.Stop },
                3 when pilot => new(FunctionKind.Drive, new(60, 83)) { Flight = new(AirMode.Hover, 1, 1, LaunchAction.Guide) },
                _ => null
            };
            return ValueTask.FromResult(new ProgramReply(request == null ? [] : [new() { Command = request }], "Старт"));
        }
    }

    private static void SharedDrive(Scenario template, Build carrier, Build air)
    {
        carrier = carrier with { Design = carrier.Design with { CapacityKg = 100 } };
        var owner = template.Actors[0] with { Local = true, CanUsePayload = false };
        ActorProfile Pilot(string id) => owner with
        {
            Actor = "Пилот " + id, Vehicle = id, Destination = new(60, 80),
            Flight = new(AirMode.Hover, 4, 1, LaunchAction.Guide)
        };
        // Each rail can use the carrier's entire budget left after idling.
        double spare = carrier.Drive.MaxWatts - carrier.Drive.IdleWatts;
        Placement Child(string id, int y, int priority = 0) =>
            new(id, air.Id, air.Version, new(new(20, 80), 0))
            { Mount = new(owner.Vehicle, new(0, y, 2), 35, 3, new(spare, 2, 1, 10), 4, priority) };
        // Reapply pressure against the same hull only after the rail has earned speed.
        var pilot = Pilot("Борт") with { Program = new("pilot", "1", External: true) };
        var pressure = template with
        {
            DurationUs = 5_000_000,
            Actors = [owner with { Program = new("drive", "1", External: true) }, pilot,
                template.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false }],
            Vehicles = [template.Vehicles[0] with { Start = new(new(20, 80), 0) }, Child(pilot.Vehicle, 3),
                template.Vehicles[1] with { Start = new(new(24, 80), 0) }],
            Goals = [template.Goals[0] with { Vehicles = [pilot.Vehicle] }, template.Goals[1]]
        };
        using var held = Episode.Load(Scenario.Write(new Catalog(2, [carrier, air])), Scenario.Write(pressure));
        held.Bind(owner.Actor, new Pressure(false));
        held.Bind(pilot.Actor, new Pressure(true));
        held.Advance(4);
        var energy = held.Machines[0].EnergyUj;
        Check.That(held.Machines[1].Pose.Position.X == 23 && held.Machines[1].Flight is { Active: LaunchAction.Guide } before &&
            Math.Abs(before.Speed - 2) < 1e-8,
            "Start the guide clear of the original impact.");
        held.RunToEnd();
        Check.That(held.Events.SingleOrDefault(e => e.Kind == "release")?.TimeUs == 5_000_000 &&
            held.Machines[1].Flight is { Carrier: null } after && Math.Abs(after.Speed - 4) < 1e-8 &&
            held.Machines[0].Pose.Position.X == 22 && held.Machines[1].Pose.Position.X == 26 &&
            energy - held.Machines[0].EnergyUj == carrier.Drive.MaxWatts * 1e6 + carrier.Assembly.SampleUj,
            "Sustained pressure holds the chassis, leaving the independent guide its speed and drive budget.");

        foreach (bool reverse in new[] { false, true })
        foreach (int priority in new[] { -1, 0 })
        {
            var a = Child("А", -3);
            var b = Child("Б", 3, priority);
            var input = template with
            {
                DurationUs = 4_000_000,
                Actors = [owner with { CanDrive = false }, template.Actors[1] with { CanDrive = false, CanUsePayload = false },
                    Pilot(reverse ? "А" : "Б"), Pilot(reverse ? "Б" : "А")],
                Vehicles = [template.Vehicles[0] with { Start = new(new(20, 80), 0) },
                    template.Vehicles[1] with { Start = new(new(140, 80), 0) }, reverse ? b : a, reverse ? a : b],
                Goals = [template.Goals[0] with { Vehicles = ["А", "Б"] }, template.Goals[1]]
            };
            using var run = Episode.Load(Scenario.Write(new Catalog(2, [carrier, air])), Scenario.Write(input));
            Machine Find(string id) => run.Machines.Single(m => m.Vehicle == id);
            string first = priority == 0 ? "А" : "Б", waiting = priority == 0 ? "Б" : "А";
            run.Advance(2);
            Check.That(Math.Abs(Find(first).Pose.Position.X - 21) < 1e-8 && Find(waiting).Pose.Position.X == 20 &&
                Find(waiting).Flight?.Active == LaunchAction.Guide,
                "Priority, then vehicle ID, allocates scarce guide power independently of roster and actor order.");
            using var saved = Episode.Resume(run.Snapshot());
            run.RunToEnd();
            saved.RunToEnd();
            var release = run.Events.Single(e => e.Kind == "release");
            Check.That(release.Source == first && release.TimeUs == 3_000_000 &&
                Math.Abs(Find(waiting).Pose.Position.X - 21) < 1e-8 &&
                Find(owner.Vehicle).EnergyUj == carrier.Assembly.Battery.CapacityUj -
                    4_000_000 * carrier.Drive.IdleWatts - 3_000_000 * spare - 5 * carrier.Assembly.SampleUj &&
                run.Snapshot() == saved.Snapshot(),
                "Guide exit frees the same power for the waiting request. Charge the carrier once across replay.");
        }
    }
}
