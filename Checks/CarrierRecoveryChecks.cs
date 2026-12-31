namespace Nrtk;

static class CarrierRecoveryChecks
{
    private const string Child = "Малый", First = "Носитель", Second = "Сменный", Pilot = "Пилот";
    private static readonly Point Start = new(20, 80), Other = new(28, 80);

    private sealed class FlightProgram(bool other, LaunchMount target) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            long cycle = call.Id.Cycle;
            int hold = other ? 7 : 5;
            FlightOrder? flight = cycle switch
            {
                1 => new(AirMode.Hover, 0, 1, LaunchAction.Release),
                3 when other => new(AirMode.Hover, 4, 0),
                _ when cycle == hold - 2 => new(AirMode.Hover, 0, -1),
                _ when cycle == hold => new(AirMode.Hover, 0, 0),
                _ when cycle == hold + 1 => new(AirMode.Hover, 0, 0, LaunchAction.Receive) { ReceiveMount = target },
                _ when cycle == hold + 3 => new(AirMode.Hover, 0, 1, LaunchAction.Release),
                _ => null
            };
            return ValueTask.FromResult(new ProgramReply(flight == null ? [] :
                [new() { Command = new(FunctionKind.Drive, other && cycle >= 3 ? Other : Start) { Flight = flight } }],
                "Явные отделение, возврат, остановка, приём и повторное отделение"));
        }
    }

    public static void Run()
    {
        var basis = Scenario.Read<Scenario>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "pass.json")));
        var carrier = FieldCatalog.Create(FieldCatalog.All.First(p => p.Domain == FieldDomain.Ground && p.Kit == KitKind.Carrier));
        var aircraft = FieldCatalog.Create(FieldCatalog.All.Single(p => p.SourceId == "air-saka" && p.Variant == "Дневной"));
        foreach (bool other in new[] { false, true }) RoundTrip(basis, carrier, aircraft, other);
        Admission(basis, carrier, aircraft);
    }

    private static void RoundTrip(Scenario basis, Build carrier, Build aircraft, bool other)
    {
        var socket = carrier.Design.AirMounts(First).Single();
        var target = carrier.Design.AirMounts(other ? Second : First).Single();
        var actor = basis.Actors[0] with { Local = true, CanUsePayload = false, Charter = "Жди" };
        var scenario = basis with
        {
            DurationUs = 12_000_000,
            Actors = [actor with { Actor = Pilot, Vehicle = Child, Feeds = [new(Child, Live: true)],
                Program = new("carrier-recovery", "1", External: true) },
                actor with { Vehicle = First, CanDrive = false, Feeds = [new(First, Live: true)] },
                basis.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false, Charter = "Жди" }],
            Vehicles = [new(Child, aircraft.Id, aircraft.Version, new(Start, 0)) { Mount = socket },
                new(First, carrier.Id, carrier.Version, new(Start, 0)),
                new(Second, carrier.Id, carrier.Version, new(Other, 0)) { Side = actor.Side },
                new(basis.Vehicles[1].Vehicle, aircraft.Id, aircraft.Version, new(new(143, 82), 0))],
            Goals = [basis.Goals[0] with { Function = FunctionKind.Camera, Vehicles = [First, Second] },
                basis.Goals[1] with { Function = FunctionKind.Camera }]
        };
        Build[] builds = [carrier, aircraft];
        scenario = scenario.ExplicitNetwork(builds);
        var from = scenario.Terminals.Single(t => t.Vehicle == Child);
        var to = scenario.Terminals.Single(t => t.Vehicle == First);
        var wire = scenario.LinkMedia(from, to, builds).Single(m => m.Line != null);
        scenario = (scenario with { Resources = [new("провод", 1024)] }).PutLink(null,
            new("С носителя", from.Id, to.Id, ["провод"], 1024, 0, Line: wire.Line), builds);
        using var run = Episode.Load(Scenario.Write(new Catalog(2, builds)), Scenario.Write(scenario));
        run.Bind(Pilot, new FlightProgram(other, target));
        Check.That(run.Connection(Child, First), "The initial cable must connect only the actual attached pair.");
        int hold = other ? 7 : 5;
        // Commands change guidance at the boundary; velocity is the incoming
        // span until the next ordinary movement step applies the explicit hold.
        run.Advance(hold + .5);
        var before = run.Machines.Single(m => m.Vehicle == Child);
        Check.That(before.Flight is { Carrier: null, Mode: AirMode.Hover, Speed: 0, Climb: 0 } &&
            !run.Connection(Child, First), $"Ordinary flight and an explicit stop reach the detached socket without a cable: {before.Flight}.");
        run.Advance(.5);
        var attached = run.Machines.Single(m => m.Vehicle == Child);
        Check.That(attached.Pose == before.Pose && attached.Z == before.Z &&
            attached.Flight is { Mode: null } && attached.Flight.Carrier == target.Carrier,
            "Receive must constrain the physically reached socket without moving or restarting the aircraft.");
        double mass = aircraft.Design.ReferenceKg + aircraft.Design.LoadKg;
        Check.That(run.Inspect(target.Carrier).MountedKg == mass &&
            run.Inspect(other ? First : Second).MountedKg == 0 &&
            run.Connection(Child, First) == !other,
            "Mass follows the actual receiving carrier once; another carrier cannot revive the old cable.");
        using var replay = Episode.Resume(run.Snapshot());
        replay.Bind(Pilot, new FlightProgram(other, target));
        Check.That(replay.Machines.Single(m => m.Vehicle == Child).Flight?.Carrier == target.Carrier &&
            replay.Connection(Child, First) == !other && replay.Inspect(target.Carrier).MountedKg == mass,
            "Resume accepts an actual fixed runtime mount and preserves mass and cable endpoint identity.");
        run.Advance(1);
        Check.That(run.View(Pilot).Self?.Flight?.Carrier == target.Carrier,
            "The operator learns the completed reception from its own delivered telemetry.");
        run.RunToEnd();
        replay.RunToEnd();
        Check.That(run.Events.Count(e => e.Kind == "release" && e.Source == Child) == 2 &&
            run.Machines.Single(m => m.Vehicle == Child).Flight is { Carrier: null, Mode: AirMode.Hover } &&
            run.Inspect(target.Carrier).MountedKg == 0 && !run.Connection(Child, First) &&
            run.Snapshot() == replay.Snapshot(),
            "The recovered aircraft releases again through the real controller, identically after resume.");
    }

    private static void Admission(Scenario basis, Build carrierBuild, Build aircraftBuild)
    {
        var terrain = new Terrain(basis.Map);
        (BattleUnit Child, BattleUnit Carrier, LaunchMount Mount, BattleUnit[] Units) Setup(
            Build? aircraft = null, Build? carrier = null, string side = "Север", PartCondition[]? conditions = null)
        {
            aircraft ??= aircraftBuild;
            carrier ??= carrierBuild;
            var parent = new BattleUnit("Север", new(First, carrier.Id, carrier.Version, new(Start, 0))
                { Conditions = conditions ?? [] }, carrier, terrain);
            var child = new BattleUnit(side, new(Child, aircraft.Id, aircraft.Version, new(Start, 0)), aircraft, terrain);
            var mount = parent.Design.AirMounts(First).Single();
            child.Position = parent.Position.Then(mount.Offset);
            Flight.Enter(child, AirMode.Hover, default, Start, 0);
            BattleUnit[] units = [parent, child];
            Launches.Validate(units, terrain);
            return (child, parent, mount, units);
        }
        void Reject((BattleUnit Child, BattleUnit Carrier, LaunchMount Mount, BattleUnit[] Units) s,
            string reason, LaunchMount? mount = null)
        {
            var pose = s.Child.Position;
            var flight = s.Child.Flight;
            string? error = Launches.Request(s.Child, new(AirMode.Hover, 0, 0, LaunchAction.Receive)
                { ReceiveMount = mount ?? s.Mount }, Start, terrain, s.Units);
            Check.That(error?.Contains(reason, StringComparison.OrdinalIgnoreCase) == true &&
                s.Child.Launch.Mount == null && s.Child.Position == pose && s.Child.Flight == flight &&
                s.Carrier.MountedKg == 0, "A refused receive must leave pose, flight and custody unchanged: " + reason);
        }
        var distant = Setup();
        distant.Child.Position = distant.Child.Position with { X = distant.Child.Position.X + .001 };
        Reject(distant, "совмещён");
        var moving = Setup();
        moving.Child.Velocity = new(.1, 0, 0);
        Reject(moving, "остановите");
        var driving = Setup();
        driving.Carrier.Target = Other;
        Reject(driving, "остановите");
        Reject(Setup(side: "Юг"), "сторону");
        var edited = Setup();
        Reject(edited, "фиксированный", edited.Mount with { Offset = edited.Mount.Offset with { Z = edited.Mount.Offset.Z + .1 } });
        Reject(edited, "фиксированный", edited.Mount with { Cradle = null });
        Reject(Setup(aircraft: aircraftBuild with { Design = aircraftBuild.Design with
            { ReferenceKg = edited.Mount.MaxMassKg + 1 } }), "массу");
        Reject(Setup(carrier: carrierBuild with { Design = carrierBuild.Design with
            { CapacityKg = carrierBuild.Design.LoadKg +
                (aircraftBuild.Design.ReferenceKg + aircraftBuild.Design.LoadKg) / 2 } }), "грузоподъёмность");
        Reject(Setup(conditions: [new(edited.Mount.Cradle!, OutageUntilUs: 100_000_000)]), "недоступен");
        var occupied = Setup();
        var rider = new BattleUnit("Север", new("Занявший", aircraftBuild.Id, aircraftBuild.Version, new(Start, 0))
            { Mount = occupied.Mount }, aircraftBuild, terrain) { Position = occupied.Child.Position };
        var roster = occupied.Units.Append(rider).ToArray();
        Launches.Validate(roster, terrain);
        string? busy = Launches.Request(occupied.Child, new(AirMode.Hover, 0, 0, LaunchAction.Receive)
            { ReceiveMount = occupied.Mount }, Start, terrain, roster);
        Check.That(busy?.Contains("занят", StringComparison.OrdinalIgnoreCase) == true &&
            occupied.Child.Launch.Mount == null && rider.Launch.Mount == occupied.Mount,
            "An occupied physical socket keeps its current rider and rejects a second aircraft.");
    }
}
