using System.Text.Json.Nodes;

namespace Nrtk;

static class PayloadDropChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var basis = Scenario.Read<Catalog>(Read("catalog.json")).Builds[0];
        var actor = pass.Actors[0] with { Local = true, CanDrive = false, FieldTarget = new(54, 80, 1) };
        var other = pass.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false };
        string id = actor.Vehicle;
        var carrier = Carrier(basis);
        var scenario = pass with
        {
            DurationUs = 10_000_000, Actors = [actor, other],
            Vehicles = [new(id, carrier.Id, 1, new(new(40, 80), 0)), new(other.Vehicle, basis.Id, 1, new(new(54, 80), 0))]
        };
        Episode Start(int charges = 1) => Episode.Load(Scenario.Write(new Catalog(2, [carrier, basis])),
            Scenario.Write(scenario with { Vehicles = [scenario.Vehicles[0] with { Charges = charges }, scenario.Vehicles[1]] }));

        SaveDuringRelease(scenario, new(2, [carrier, basis]));

        const string order = "Сбрось payload / Метка";
        var operatorProfile = actor with { FieldTarget = null, Directive = new(order) };
        Episode Directed(ActorProfile profile) => Episode.Load(Scenario.Write(new Catalog(2, [carrier, basis])),
            Scenario.Write(scenario with { Actors = [profile, other] }));
        using var directed = Directed(operatorProfile);
        directed.Advance(1);
        using var resumedOrder = Episode.Resume(directed.Snapshot());
        directed.RunToEnd();
        resumedOrder.RunToEnd();
        Check.That(directed.EventsFor(actor.Actor).Single(e => e.Request != null).Request is
            { Part: "payload", Load: "Метка", TargetZ: null } && directed.Machines[0].Charges == 1 &&
            directed.Events.Count(e => e.Kind == "drop.release") == 1 && resumedOrder.Snapshot() == directed.Snapshot(),
            "One revision operates one selected physical load, including after a resume.");

        const string custom = "Метка; Остановись";
        var named = carrier with { Effect = carrier.Effect with { Load = carrier.Effect.Load with { Name = custom } } };
        string? target = ReferenceProgram.PayloadName("payload", custom, DeliveryMode.Drop, unique: true);
        var driver = operatorProfile with { CanDrive = true, Directive = new($"Сбрось {target}") };
        using var example = Episode.Load(Scenario.Write(new Catalog(2, [named, basis])),
            Scenario.Write(scenario with { Actors = [driver, other] }));
        example.Advance(1);
        Check.That(example.EventsFor(actor.Actor).Single(e => e.Request != null).Request is
            { Function: FunctionKind.Payload, Part: "payload", Load: custom },
            "A load name must not turn a suggested drop into a stop command.");

        // Issue from reserve with one armed and one inert object. Recall while the slide is moving.
        const string depot = "Склад";
        var entry = new StockOrder("Ввод", depot, id, id);
        var reserve = scenario with
        {
            DurationUs = 16_000_000, Actors = [operatorProfile, other],
            Vehicles = [scenario.Vehicles[0] with { Charges = 1 }, scenario.Vehicles[1]],
            Boards = [new(actor.Side, depot, [], [])],
            Terminals = [new(id, id, "radio", 4096, Addresses: [id, actor.Actor, depot]),
                new(other.Vehicle, other.Vehicle, "radio", 4096, Addresses: [other.Vehicle, other.Actor])],
            Permissions = [new(new(actor.Actor, PermissionKind.IssueStock, depot, Scope: "резерв"))],
            Stock = [new(id, depot, "резерв", StockKind.Equipment)],
            SupplyRoutes = [new(depot, id, true, 1, 1_000_000, 1_000_000)],
            Deliveries = [new(0, actor.Actor, entry), new(5_000_000, actor.Actor, entry with { Cancel = true }),
                new(10_000_000, actor.Actor, entry with { Id = "Повтор" })]
        };
        using var issued = Episode.Load(Scenario.Write(new Catalog(2, [carrier, basis])), Scenario.Write(reserve));
        issued.Advance(5);
        Check.That(issued.Inventory.Requests.Single().ReturnFrom == StockStage.Ready &&
            issued.Inspect(id).Mechanics.Active?.PartId == "first", "No departure during the release.");
        var serial = issued.PartState(id, "first").Serial;
        issued.Advance(4);
        Check.That(issued.Inventory.Balances.Single().Free == 1 && !issued.Machines.Any(m => m.Vehicle == id),
            "A spent object on the ground cannot hold its former carrier in the field.");
        var body = issued.Detached(id).Single();
        using var stored = Episode.Resume(issued.Snapshot());
        issued.RunToEnd();
        stored.RunToEnd();
        Check.That(stored.Snapshot() == issued.Snapshot() && stored.Detached(id).Single() == body &&
            stored.Machines.Single(m => m.Vehicle == id).Charges == 0 && stored.PartState(id, "first").Serial == serial &&
            stored.Inspect(id).Design.OnBoard("second") && stored.Inspect(id).Design.LoadKg == carrier.Design.LoadKg - .25 &&
            stored.Events.Count(e => e.Kind == "drop.release") == 1, "Reissue cannot reload or move the spent object.");

        foreach (var rejected in new[] { operatorProfile with { CanUsePayload = false },
            operatorProfile with { Directive = new("Сбрось payload / Другая") },
            operatorProfile with { Directive = new("Примени payload / Метка / 40 80 1") },
            operatorProfile with { Directive = new("Освободи first") } })
        {
            using var denied = Directed(rejected);
            denied.RunToEnd();
            Check.That(denied.EventsFor(actor.Actor).All(e => e.Request == null) && denied.Machines[0].Charges == 2,
                "No fallback to another load, mode or authority.");
        }
        using var driving = Directed(operatorProfile with { CanDrive = true, Directive = new("К точке 80 80") });
        driving.Advance(2);
        driving.SetDirective(actor.Actor, new(order));
        driving.Advance(2);
        Check.That(driving.Machines[0].Pose.Position.X > 40 && driving.Machines[0].Charges == 2 &&
            driving.EventsFor(actor.Actor).All(e => e.Request?.Function != FunctionKind.Payload),
            "The operator waits for a stationary carrier.");

        var machine = new BattleUnit(actor.Side, scenario.Vehicles[0], carrier, new Terrain(pass.Map));
        var drop = machine.Devices(machine.Allocate(), FunctionKind.Payload).Single();
        var sample = new Telemetry(id, 1, 0, scenario.Vehicles[0].Start, 100, 2, false, true, true, null) { Devices = [drop] };
        var view = new ActorView(actor.Actor, 0, sample, 0, new(id, 0, new(80, 80), 0), 0);
        var direct = new DeviceStatus("ordinary", FunctionKind.Payload, "Свет", 1, 0, null);
        var request = new Request(FunctionKind.Payload, default) { Part = drop.Part };
        Check.That(drop.Use is { Mode: DeliveryMode.Drop, DelayUs: 1_000_000 } use && use.ShotUj == carrier.Assembly.ShotUj &&
            Operators.Decide(operatorProfile, view).Request == null &&
            Operators.Decide(operatorProfile, view with { Self = sample with { Devices = [drop, direct] } }).Request is
                { Part: "ordinary", Load: "Свет" } &&
            Operators.Decide(operatorProfile, view with { NowUs = actor.MaxAgeUs }, false, request).Request == null &&
            Operators.Decide(operatorProfile, view with { Self = sample with { NavigationAvailable = false } }, false, request).Request == null &&
            Operators.Decide(operatorProfile, view, false, request).Request is { Part: "payload", Load: "Метка" },
            "Fresh observations select only ordinary devices. A drop needs its own instruction and fresh telemetry.");
        Check.That(!machine.Mechanisms().Any(m => m.Releasable && m.Part is "payload" or "slide" or "first" or "second"),
            "The generic mechanism operator cannot release either the application device or its reserved children.");

        using var run = Start();
        var initial = run.Inspect(id);
        Check.That(initial.ArmedDrops is ["first"] && initial.Design.OnBoard("second") &&
            run.RequestMechanical(id, new("first", MechanicalAction.Release)) != null &&
            run.RequestMechanical(id, new("slide", MechanicalAction.Release)) != null &&
            !WorkOrder.MountAllows(carrier, carrier.Design.Get("first"), WorkKind.Install),
            "One loaded slot, one inert physical object, no generic release or installation bypass.");
        run.Advance(1);
        run.SetControl(id, FunctionKind.Payload, false);
        using var preparing = Episode.Resume(run.Snapshot());
        run.Advance(2);
        Check.That(run.Inspect(id).Mechanics.Active is { PartId: "first" } && run.Machines[0].Charges == 1 &&
            run.Inspect(id).Design.LoadKg == initial.Design.LoadKg, "Powered travel alone cannot spend or release a load.");
        using var sliding = Episode.Resume(run.Snapshot());
        using var cancelled = Episode.Resume(run.Snapshot());
        Check.That(cancelled.RequestMechanical(id, new("first", MechanicalAction.Cancel)) == null, "Cancel before separation.");
        cancelled.RunToEnd();
        Check.That(cancelled.Machines[0].Charges == 1 && cancelled.Inspect(id).ArmedDrops is ["first"] &&
            cancelled.Loose(id).Length == 0 && cancelled.Events.Count(e => e.Kind == "effect.interrupted") == 1,
            "Cancellation retains the object and its stock, with no delayed effect.");
        run.Advance(1);
        Check.That(run.Events.Single(e => e.Kind == "drop.release").TimeUs == 4_000_000 &&
            run.Inspect(id).Design.LoadKg == initial.Design.LoadKg - .25 && run.Machines[0].Charges == 0 &&
            run.Loose(id).Single().BaseZ > .5 && run.Fields.Zones.Count == 0, "Spend and transfer mass at actual separation.");
        var forged = System.Text.Json.Nodes.JsonNode.Parse(run.Snapshot())!;
        forged["Units"]![0]!["Equipment"]!["Stocks"]![0]!["Charges"] = 1;
        try
        {
            using var invalid = Episode.Resume(forged.ToJsonString());
            throw new InvalidOperationException("A released object cannot remain in stock.");
        }
        catch (InvalidDataException) { }
        using var falling = Episode.Resume(run.Snapshot());
        using var cut = Episode.Resume(run.Snapshot());
        cut.CutLine(id, "device");
        cut.RunToEnd();
        run.RunToEnd();
        foreach (var resumed in new[] { preparing, sliding, falling })
        {
            resumed.RunToEnd();
            Check.That(resumed.Snapshot() == run.Snapshot(), "Resume the exact physical operation without a replay.");
        }
        Check.That(run.Events.Single(e => e.Kind == "zone.start").TimeUs is > 4_000_000 and < 5_000_000 &&
            run.Fields.Zones.Single().Center.DistanceTo(new(39.8, 81.6)) < 1e-8 &&
            Math.Abs(run.Fields.Zones.Single().Z - run.Terrain.HeightAt(new(39.8, 81.6))) < 1e-8
            && cut.Fields.Zones.SequenceEqual(run.Fields.Zones) &&
            run.Inspect(id).ArmedDrops.Length == 0 && run.Inspect(id).Design.OnBoard("second"),
            "Only first contact at the actual world position acts, even if the source later loses power.");
        var delivered = falling.ResearchResults().Highlights;
        var stopped = cancelled.ResearchResults().Highlights;
        var release = delivered.Single(h => h.Kind == "drop.release");
        Check.That(release.CommandId != null && falling.Events[release.Order - 1].Kind == "drop.release" &&
            delivered.Any(h => h.Kind == "zone.start" &&
                h.CommandId == release.CommandId && h.TimeUs > release.TimeUs) &&
            stopped.Any(h => h.Kind == "effect.interrupted") &&
            stopped.All(h => h.Kind != "drop.release"),
            "Research highlights distinguish release, subsequent contact and cancellation before release.");
        using var both = Start(2);
        both.RunToEnd();
        Check.That(both.Events.Count(e => e.Kind == "drop.release") == 2 && both.Fields.Zones.Count == 2 &&
            both.Loose(id).Length == 2 && both.Machines[0].Charges == 0,
            "Consecutive charges release distinct physical objects once.");
        using var empty = Start(0);
        empty.RunToEnd();
        Check.That(empty.Loose(id).Length == 0 && empty.Fields.Zones.Count == 0 &&
            empty.Inspect(id).Design.LoadKg == initial.Design.LoadKg, "Empty stock cannot create a free effect or mass change.");
    }

    private static void SaveDuringRelease(Scenario scenario, Catalog catalog)
    {
        var carrier = scenario.Vehicles[0] with { Charges = 1 };
        var area = scenario.Goals[0] with { Center = carrier.Start.Position, RadiusM = 2 };
        var defense = scenario.Goals[1] with { Center = area.Center, RadiusM = 2 };
        var plan = scenario with { Vehicles = [carrier, scenario.Vehicles[1]] };
        var contest = plan with { EndWhen = area.Side, Goals = [scenario.Goals[0], defense] };
        foreach (var setup in new[]
        {
            plan with { DurationUs = 3_000_000, Goals = [area, scenario.Goals[1]] },
            contest with { Contest = new(BattleKind.Position, 6) },
            contest with { Contest = new(BattleKind.Flag) }
        })
        {
            using var run = Episode.Load(Scenario.Write(catalog), Scenario.Write(setup));
            run.Advance(3);
            Check.That(run.Inspect(carrier.Vehicle).Mechanics.Active is { PartId: "first" } &&
                run.Machines[0].Charges == 1 && !run.Machines[0].Payload, "Still attached, but unavailable during release.");
            if (setup.Contest == null)
                Check.That(run.Finished && !run.Results[0].Achieved && run.Results[0].Reason.Contains("Сброс занят"),
                    "The deadline falls inside the slide travel.");
            else
                Check.That(!run.Finished && run.Contest is { HeldUs: 0, Flag: null or FlagState.Dropped },
                    "The releasing carrier cannot hold the position or keep the flag.");

            string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.nrtk");
            try
            {
                run.Save(path);
                using var restored = Episode.LoadSave(path);
                Check.That(run.Snapshot() == restored.Snapshot(), "Restore the exact mid-release objective state.");
                if (!run.Finished)
                {
                    run.RunToEnd();
                    restored.RunToEnd();
                    Check.That(run.Snapshot() == restored.Snapshot(), "Resume capture or flag play without replaying a release.");
                }
            }
            finally { File.Delete(path); }
        }
    }

    // Use the same moving support and clearance as the mechanical drop checks.
    internal static void Direct(Scenario plan, Build carrier, Build receiver, Part cargo, IActorProgram pilot)
    {
        var frame = carrier.Design;
        var provider = frame.Get("payload");
        var at = frame.PoseOf(cargo.Id);
        var socket = new Port("rack", "deck", [Service.Mount], PortDirection.Out,
            new(0, 4, at.Z - frame.PoseOf(provider.Id).Z), MaxKg: 4, MaxSizeM: 2);
        var parts = frame.Parts.Select(p => p == provider ? p with
        {
            Profile = p.Profile with { Ports = [.. p.Profile.Ports, socket] }
        } : p == cargo ? p with { Parent = provider.Id, Mount = socket.Id } : p == frame.Root ? p with
        {
            Profile = p.Profile with { Ports = [.. p.Profile.Ports.Select(port =>
                port.Id == "payload" ? port with { MaxSizeM = 50, MaxKg = 8 } : port)] }
        } : p).ToArray();
        var source = carrier with
        {
            Assembly = carrier.Assembly with { Charges = 1 }, Design = frame with { Parts = parts },
            Effect = new(new("Условный", 1, 1, 1, DeliveryMode.Drop, ReleaseMount: socket.Id),
                new("Предмет", 1, 1), new(1, 0))
        };
        var setup = plan with
        {
            Actors = [plan.Actors[0] with { CanUsePayload = true, FieldTarget = new(60, 85, 1) }, plan.Actors[1]],
            Vehicles = [plan.Vehicles[0], plan.Vehicles[1] with { Start = new(new(44, 84), 0) }]
        };
        using var moving = Episode.Load(Scenario.Write(new Catalog(2, [source, receiver])), Scenario.Write(setup));
        moving.Bind(plan.Actors[1].Actor, pilot);
        moving.RunToEnd();
        var hit = moving.Events.Single(e => e.Kind == "effect.hit");
        Check.That(hit.Detail.Contains($"{plan.Vehicles[1].Vehicle} · Основа «{receiver.Design.Root.Profile.Name}» · hull · прочность") &&
            hit.TimeUs > 3_000_000 && hit.Audience == null &&
            moving.Events.Count(e => e.Kind == "contact") == 3,
            "First support is the moving receiver's hull. Falling again after it leaves cannot reapply the effect.");

        // The contact itself breaks a weak hull. A stronger hull survives the
        // impact and is disabled by the same command's subsequent effect.
        var budget = new Budget(plan.Actors[0].Side, 500);
        var lethal = source with { Effect = source.Effect with { Load = new("Предмет", 100, 1) } };
        var weak = setup.Vehicles[1] with { Conditions = [new("hull", 1)] };
        var victim = weak.Vehicle;
        long hull = Prices.Quote(receiver).Lines.Single(l => l.Serial == Spare.OriginalSerial(receiver.Id, "hull")).Amount;
        foreach (var recipient in new[] { weak, setup.Vehicles[1] })
        {
            var game = setup with { Vehicles = [setup.Vehicles[0], recipient], Budget = budget };
            using var flight = Episode.Load(Scenario.Write(new Catalog(2, [lethal, receiver])), Scenario.Write(game));
            flight.Bind(plan.Actors[1].Actor, pilot);
            flight.Advance(2);
            var release = flight.Events.Single(e => e.Kind == "drop.release");
            Check.That(flight.PlayerScore == null && !flight.Events.Any(e => e.Kind == "contact") &&
                flight.PartState(victim, "hull").Durability > 0, "The physical load is still in flight.");
            var checkpoint = flight.Snapshot();
            var premature = JsonNode.Parse(checkpoint)!;
            var losses = premature["Losses"]!.AsArray();
            Check.That(losses.Count == 0, "A pending command has not disabled any hardware.");
            losses.Add(new JsonObject { ["Serial"] = Spare.OriginalSerial(victim, "hull"), ["CommandId"] = release.CommandId });
            try
            {
                using var broken = Episode.Resume(premature.ToJsonString());
                throw new Exception("The same command cannot have earned credit and still be in flight.");
            }
            catch (InvalidDataException) { }
            using var restored = Episode.Resume(checkpoint);
            restored.Bind(plan.Actors[1].Actor, pilot);
            flight.RunToEnd();
            restored.RunToEnd();
            var impact = restored.Events.Single(e => e.Kind == "effect.hit");
            Check.That(impact.CommandId == release.CommandId && restored.PartState(victim, "hull").Durability == 0 &&
                restored.PlayerScore == new MaterialScore(budget.Side, hull, 0) && restored.Snapshot() == flight.Snapshot(),
                "A released load earns the actual moving receiver's hull once, across contact and effect.");
        }

        var inert = plan with
        {
            Budget = budget,
            Vehicles = [plan.Vehicles[0], weak with { Start = new(new(50, 84), 0) }],
            Actors = [plan.Actors[0], plan.Actors[1] with { CanDrive = false, Program = plan.Actors[0].Program }]
        };
        using var passive = Episode.Load(Scenario.Write(new Catalog(2, [carrier, receiver])), Scenario.Write(inert));
        Check.That(passive.RequestMechanical(plan.Vehicles[0].Vehicle, new(cargo.Id, MechanicalAction.Release)) == null,
            "Release the same unarmed body without a payload command.");
        passive.RunToEnd();
        Check.That(passive.PartState(victim, "hull").Durability == 0 && passive.PlayerScore?.Destroyed == 0,
            "A neutral mechanical contact can disable a part without earning any credit.");

        parts[Array.FindIndex(parts, p => p.Id == cargo.Id)] = cargo with
        {
            Parent = provider.Id, Mount = socket.Id, Local = new(0, 0, cargo.Profile.HeightM / 2 - at.Z)
        };
        parts[Array.FindIndex(parts, p => p.Id == provider.Id)] = provider with
        {
            Profile = provider.Profile with { Ports = [.. provider.Profile.Ports, socket with { MaxSizeM = 50 }] }
        };
        using var supported = Episode.Load(Scenario.Write(new Catalog(2, [source, receiver])), Scenario.Write(setup));
        supported.Bind(plan.Actors[1].Actor, pilot);
        supported.RunToEnd();
        Check.That(supported.Events.Single(e => e.Kind == "effect.miss").TimeUs ==
            supported.Events.Single(e => e.Kind == "drop.release").TimeUs,
            "Immediate ground support consumes one point effect at separation, without hitting its own body.");
    }

    private static Build Carrier(Build basis)
    {
        var parts = basis.Design.Parts.Where(p => p.Id != "generator").ToList();
        var root = basis.Design.Root;
        parts[parts.IndexOf(root)] = root with { Profile = root.Profile with
        {
            Ports = [.. root.Profile.Ports.Select(p => p.Id == "payload" ? p with { MaxSizeM = 6, MaxKg = 10 } : p)]
        } };
        var provider = basis.Design.Get("payload");
        parts[parts.IndexOf(provider)] = provider with { Profile = provider.Profile with
        {
            Ports = [.. provider.Profile.Ports, new("rack", "deck", [Service.Mount], PortDirection.Out, default,
                MaxSizeM: 6, MaxKg: 3)]
        } };
        var rail = PartTemplates.Create(PartKind.Joint);
        parts.Add(new("slide", rail with
        {
            Joint = new(JointAxis.Slide, 0, 1.6, .8, 30),
            Ports = [.. rail.Ports.Select(p => p.Id == "top" ? p with { Mode = "deck", At = default, Slots = 2 } : p)]
        }, "payload", "rack", default));
        var box = PartTemplates.Create(PartKind.Cargo) with { MassKg = .25, WidthM = .15, LengthM = .15, HeightM = .15 };
        parts.Add(new("first", box, "slide", "top", new(-.2, 0, 0), true));
        parts.Add(new("second", box, "slide", "top", new(.2, 0, 0), true));
        return basis with
        {
            Id = "Устройство", Assembly = basis.Assembly with { Charges = 2 },
            Design = basis.Design with
            {
                Parts = [.. parts],
                Connections = [.. basis.Design.Connections.Select(c => c.To == "payload" && c.Service == Service.Power
                    ? c with { Line = "device" } : c),
                    new("battery", "out", "slide", "in", Service.Power),
                    new("controller", "bus", "slide", "bus", Service.Control)]
            },
            Effect = new(new("Тест", 1_000_000, 4_000_000, 1, DeliveryMode.Drop, ReleaseMount: "rack"),
                new("Метка", 1, 1), new(0, 0, 1, new(20_000_000, .5, 1)))
        };
    }
}
