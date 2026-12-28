namespace Nrtk;

static class AirCarrierChecks
{
    private const string Small = "Малый";

    private static void GiveOrder(Episode run)
    {
        run.Paused = true;
        run.SetDirective("Пилот", new("Действуй"));
        run.Paused = false;
    }

    public static void Run()
    {
        var template = Scenario.Read<Scenario>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "pass.json")));
        var air = FieldCatalog.All.Where(p => p.Domain == FieldDomain.Air).ToArray();
        var carriers = air.Where(p => p.Kit == KitKind.Carrier).Select(p => FieldCatalog.Create(p)).ToArray();
        var saka = FieldCatalog.Create(air.Single(p => p.SourceId == "air-saka" && p.Variant == "Дневной"));
        var mother = FieldCatalog.Create(air.Single(p => p.SourceId == "air-bm24"));
        string id = template.Vehicles[0].Vehicle;
        Episode Start(Build source, LaunchMount? mount, PartCondition[]? conditions = null,
            Func<Scenario, Scenario>? edit = null)
        {
            var actor = template.Actors[0] with { Local = true, CanUsePayload = false };
            var attached = actor with
            {
                Actor = "Пилот", Vehicle = Small, Charter = "Жди", CruiseAltitudeM = 9, Feeds = [new(Small, Live: true)],
                Flight = new(AirMode.Hover, 1, 1, LaunchAction.Release)
            };
            var input = template with
            {
                PlayerSide = actor.Side, DurationUs = 8_000_000,
                Actors = [attached, actor with { Flight = source.Flight!.Hover != null ?
                    new(AirMode.Hover, 2, 1, LaunchAction.Vertical) : new(AirMode.Wing, 13, 1, LaunchAction.Runway),
                    Destination = new(110, 80) },
                    template.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false }],
                Vehicles = [new(Small, saka.Id, saka.Version, new(new(5, 50), 0)) { Mount = mount },
                    new(id, source.Id, source.Version, new(new(20, 80), 0)) { Conditions = conditions ?? [] },
                    new(template.Vehicles[1].Vehicle, saka.Id, saka.Version, new(new(143, 82), 0))],
                Goals = [template.Goals[0] with { Function = FunctionKind.Camera, Vehicles = [id] }, template.Goals[1] with { Function = FunctionKind.Camera }]
            };
            return Episode.Load(Scenario.Write(new Catalog(2, [source, saka])), Scenario.Write(edit?.Invoke(input) ?? input));
        }

        Check.That(carriers.Length == 6, "Exercise all six flying carriers.");
        foreach (var source in carriers)
        {
            var socket = source.Design.AirMounts(id).Single();
            using var run = Start(source, socket);
            run.Advance(2);
            var parent = run.Machines[1];
            var child = run.Machines[0];
            Check.That((parent.Z > 0 || parent.Pose.Position.X > 20) &&
                child.Flight?.Carrier == id && Math.Abs(child.Z - parent.Z - socket.Offset.Z) < 1e-8 &&
                child.Pose.Position.DistanceTo(parent.Pose.Position) < 1e-8,
                "The mounted aircraft follows its actual socket through flight or runway motion, even when listed first.");
        }

        var seat = mother.Design.AirMounts(id).Single();
        using var loaded = Start(mother, seat);
        using var empty = Start(mother, null);
        Check.That(loaded.RequestMechanical(id, new(seat.Cradle!, MechanicalAction.Release)) != null,
            "An occupied release module cannot be dropped with its aircraft still attached.");
        loaded.Advance(2);
        empty.Advance(2);
        var watts = mother.Flight!.Hover!.Reference.Watts;
        double kg = saka.Design.ReferenceKg + saka.Design.LoadKg;
        double delta = (watts.Full - watts.Empty) * kg / mother.Design.CapacityKg + kg * 9.81 / mother.Flight.UpEfficiency;
        long Extra() => empty.Machines[1].EnergyUj - loaded.Machines[1].EnergyUj;
        Check.That(Math.Abs(Extra() - delta * 1e6) <= 1, "Hover and ascent each account for the child's mass once.");
        using var saved = Episode.Resume(loaded.Snapshot());
        loaded.Advance(1);
        saved.Advance(1);
        GiveOrder(loaded);
        GiveOrder(saved);
        loaded.Advance(1);
        empty.Advance(2);
        long spent = Extra();
        Check.That(loaded.Events.Single(e => e.Kind == "release").TimeUs == 4_000_000 &&
            loaded.Machines[0].Flight is { Carrier: null, Mode: AirMode.Hover, Speed: 2, Climb: 1 } &&
            Math.Abs(loaded.Machines[0].Z - loaded.Machines[1].Z - seat.Offset.Z) < 1e-8,
            "SAKA inherits the BM-24's speed and climb at release, not its own requested speed.");
        loaded.RunToEnd();
        empty.RunToEnd();
        saved.RunToEnd();
        Check.That(Math.Abs(Extra() - spent) <= 1 && !loaded.Events.Any(e => e.Kind == "contact") &&
            loaded.Snapshot() == saved.Snapshot(),
            "Release ends the carrier's extra draw immediately and replays exactly.");

        using var disabled = Start(mother, seat, [new(seat.Cradle!, OutageUntilUs: 4_500_000)]);
        disabled.Advance(3);
        GiveOrder(disabled);
        disabled.RunToEnd();
        Check.That(disabled.Events.Count(e => e.Source == Small && e.Kind == "refused") == 1 &&
            disabled.Machines[0].Flight is { Outcome: not null } status && status.Carrier == id &&
            !disabled.Events.Any(e => e.Kind == "release"),
            "An offline cradle cannot open. Restoring it creates no fresh request.");

        var d = mother.Design;
        const string replacement = "Гнездо 2";
        var copy = mother with { Design = d with
        {
            Parts = [.. d.Parts.Select(p => p.Id == seat.Cradle ? p with { Id = replacement } : p)],
            Connections = [.. d.Connections.Select(c => c.To == seat.Cradle ?
                c with { To = replacement, Line = c.Service.ToString() } : c)]
        } };
        var renamed = copy.Design.AirMounts(id).Single();
        using var custom = Start(copy, renamed);
        custom.Advance(3);
        GiveOrder(custom);
        custom.RunToEnd();
        Check.That(renamed.Cradle == replacement && custom.Events.Count(e => e.Kind == "release") == 1,
            "A copied module's binding follows the selected physical part.");

        foreach (var service in new[] { Service.Power, Service.Control })
        {
            using var open = Start(copy, renamed);
            open.Advance(2);
            open.CutLine(id, service.ToString());
            using var withoutLine = Episode.Resume(open.Snapshot());
            GiveOrder(withoutLine);
            withoutLine.RunToEnd();
            Check.That(withoutLine.Machines[0].Flight?.Carrier == id &&
                withoutLine.Events.Any(e => e.Source == Small && e.Kind == "refused"),
                "A missing power or control wire blocks the real release after restoring a climb.");
        }

        void Reject(Build source, LaunchMount candidate, string reason = "узел отделения", Func<Scenario, Scenario>? edit = null)
        {
            try { using var invalid = Start(source, candidate, edit: edit); }
            catch (InvalidDataException e) when (e.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) { return; }
            throw new InvalidOperationException("An invalid airborne mounting was accepted.");
        }
        Reject(copy, seat);
        Reject(mother, seat with { Offset = new(0, 0, 5) });
        Reject(mother, seat with { Guide = new(100, 2, 1, 10), LengthM = 2 });
        Reject(mother with { Design = d with { CapacityKg = d.LoadKg + kg / 2 } }, seat, "грузоподъёмность");
        Reject(mother, seat, "уже занят", s => s with
        {
            Vehicles = [.. s.Vehicles, s.Vehicles[0] with { Vehicle = "Второй", Side = s.PlayerSide }]
        });
        Reject(mother, seat, "способ отделения", s => s with
        {
            Vehicles = [s.Vehicles[0], s.Vehicles[1] with { Mount = seat with { Carrier = Small } }, s.Vehicles[2]]
        });
        Reject(saka with { Id = "Наблюдатель" }, seat);
    }
}
