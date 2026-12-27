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
        Episode Start(Build aircraft, LaunchAction action, double obstacleX = 140, double? netZ = null, long? cut = null)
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
                Sites = netZ is double z ? [new("net", SiteKind.Net, new(new(20, 80), 1, .2, BaseZ: z))] : [],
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
}
