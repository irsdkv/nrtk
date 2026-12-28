namespace Nrtk;

static class SingleUseChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var basis = Scenario.Read<Catalog>(Read("catalog.json")).Builds[0];
        var device = basis.Design.Owner(FunctionKind.Payload)!;
        var carrier = basis with
        {
            Id = "Носитель", Assembly = basis.Assembly with { Charges = 1 },
            Effect = new(new("Тест", 3_000_000, 6_000_000, 1, DeliveryMode.SingleUse, 5),
                new("Метка", 1, 1), new(2, 0, .5))
        };
        var actor = scenario.Actors[0] with { Local = true, CanDrive = true, FieldTarget = new(44, 80, .85) };
        var other = scenario.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false };
        string vehicle = actor.Vehicle;
        var setup = scenario with
        {
            Actors = [actor, other], DurationUs = 7_000_000, CommandLifetimeUs = 500_000,
            Vehicles = [new(vehicle, carrier.Id, 1, new(new(40, 80), Math.PI)),
                new(other.Vehicle, basis.Id, 1, new(new(44, 80), 0))]
        };
        Episode Start(Scenario? plan = null, Build? source = null) =>
            Episode.Load(Scenario.Write(new Catalog(2, [source ?? carrier, basis])), Scenario.Write(plan ?? setup));

        var issued = actor with { FieldTarget = null, Directive = new("Примени payload / Метка / 44 80 0,85") };
        var mixed = carrier with { Payloads = [new(device.Id, basis.Effect, 1), new(device.Id, carrier.Effect, 1)] };
        var fixedPoint = setup with { DurationUs = 10_000_000, Actors = [actor with { CanDrive = false }, other] };
        using var aimed = Start(fixedPoint, mixed);
        aimed.Advance(2);
        using var replay = Episode.Resume(aimed.Snapshot());
        using var authorized = Episode.Resume(aimed.Snapshot());
        authorized.SetDirective(actor.Actor, issued.Directive);
        aimed.RunToEnd();
        replay.RunToEnd();
        authorized.RunToEnd();
        Check.That(aimed.EventsFor(actor.Actor).Single(e => e.Request != null).Request!.Load == basis.Effect.Load.Name &&
            aimed.Machines[0].Charges == 1 && !aimed.Inspect(vehicle).Damage.CarrierSpent &&
            replay.Snapshot() == aimed.Snapshot() && authorized.Inspect(vehicle).Damage.CarrierSpent,
            "After the ordinary load runs out, a fixed point cannot replace an explicit single-use order.");

        using var deliberate = Start(setup with { Actors = [issued, other] });
        deliberate.RunToEnd();
        Check.That(deliberate.EventsFor(actor.Actor).Single(e => e.Request != null).Request is
            { Part: "payload", Load: "Метка", TargetZ: .85 } && deliberate.Inspect(vehicle).Damage.CarrierSpent,
            "The explicit point instruction uses the chosen single-use device once.");
        using var automatic = Start(setup with { Actors = [issued with { CanDrive = false, Directive = null }, other] });
        automatic.RunToEnd();
        Check.That(automatic.EventsFor(actor.Actor).All(e => e.Request == null) && automatic.Machines[0].Charges == 1,
            "A nearby machine does not trigger an automatic single-use command.");

        using var run = Start();
        run.Advance(1);
        Check.That(run.Machines[0].Charges == 1 && !run.Inspect(vehicle).Damage.CarrierSpent &&
            run.Events.Count(e => e.Kind == "accepted") == 1,
            "Starting a conditional delivery reserves the device but keeps its load and carrier.");
        run.SetControl(vehicle, FunctionKind.Payload, false);
        using var resume = Episode.Resume(run.Snapshot());
        run.RunToEnd();
        resume.RunToEnd();
        using var spent = Episode.Resume(run.Snapshot());
        Check.That(run.Snapshot() == resume.Snapshot() && spent.Events.Single(e => e.Kind == "carrier.spent").TimeUs == 4_000_000
            && spent.Events.Any(e => e.Kind == "effect.hit") && spent.Inspect(vehicle).Damage.CarrierSpent
            && spent.PartState(other.Vehicle, device.Id).Durability < device.Profile.Resistance.Durability
            && spent.Machines[0] is { Charges: 0, Drive: false, Camera: false, Payload: false }
            && spent.Footprint(vehicle).Length == carrier.Design.Parts.Count(p => carrier.Design.OnBoard(p.Id)),
            "Handover and command expiry leave an admitted use intact, spend once, and retain the disabled geometry.");

        using var far = Start(setup with { Actors = [actor with { FieldTarget = new(44, 80, 10) }, other] });
        far.RunToEnd();
        Check.That(far.Events.Any(e => e.Kind == "refused" && e.Detail.Contains("досягаемости"))
            && far.Machines[0] is { Charges: 1, Drive: true } && !far.Inspect(vehicle).Damage.CarrierSpent,
            "Vertical separation alone can put a point out of reach without spending the load.");

        using var moved = Start();
        moved.Advance(1);
        moved.SetDirective(actor.Actor, new("Без воздействия; К точке 32 80"));
        moved.RunToEnd();
        Check.That(moved.Machines[0].Pose.Position.X < 39 && moved.Machines[0].Charges == 1 &&
            moved.Events.Single(e => e.Kind == "effect.interrupted").Detail.Contains("досягаемости") &&
            !moved.Inspect(vehicle).Damage.CarrierSpent, "The carrier's actual position governs the final check.");

        using var interrupted = Start(source: carrier with
        {
            Design = carrier.Design with
            {
                Connections = [.. carrier.Design.Connections.Select(c => c.To == device.Id && c.Service == Service.Power
                    ? c with { Line = "Питание" } : c)]
            }
        });
        interrupted.Advance(1);
        interrupted.CutLine(vehicle, "Питание");
        interrupted.RunToEnd();
        Check.That(interrupted.Events.Count(e => e.Kind == "effect.interrupted") == 1 &&
            interrupted.Machines[0] is { Charges: 1, Drive: true } && !interrupted.Inspect(vehicle).Damage.CarrierSpent,
            "A severed supply line cancels before use, preserving charge and drive.");

        using var miss = Start(source: carrier with
        {
            Effect = carrier.Effect with { Delivery = carrier.Effect.Delivery with { HitChance = 0 } }
        });
        miss.RunToEnd();
        Check.That(miss.Events.Count(e => e.Kind == "effect.miss") == 1 && miss.Machines[0].Charges == 0 &&
            miss.Inspect(vehicle).Damage.CarrierSpent, "A miss does not refund an irreversible use.");

        const string board = "Склад", spare = "Запас", site = "Пост";
        string root = carrier.Design.Root.Id;
        var service = setup with
        {
            People = [new("Мастер", actor.Side, false, true, 0, 0)],
            WorkSites = [new(site, actor.Side, 1)],
            Terminals = [new(vehicle, vehicle, "radio", 4096, Addresses: [vehicle, actor.Actor, board]),
                new(other.Vehicle, other.Vehicle, "radio", 4096, Addresses: [other.Vehicle, other.Actor])],
            Boards = [new(actor.Side, board, [], [])],
            Permissions = [new(new(actor.Actor, PermissionKind.IssueStock, board, Scope: "запас"))],
            Stock = [new(spare, board, "запас", StockKind.Consumable)],
            WorkOrders = [new("Ремонт", site, vehicle, root, WorkKind.Repair, 1_000_000, spare)],
            SupplyRoutes = [new(board, vehicle, true, 1, 1_000_000, 1_000_000)],
            Deliveries = [new(3_000_000, actor.Actor, new("1", board, spare, vehicle))]
        };
        using var blocked = Start(service);
        blocked.Advance(4);
        using var later = Episode.Resume(blocked.Snapshot());
        later.RunToEnd();
        Check.That(later.Jobs is [{ Stage: WorkStage.Waiting }] && later.Inspect(vehicle).Damage.CarrierSpent &&
            later.PartState(vehicle, root).Durability == 0, "Repairs cannot reactivate an already spent carrier.");

        using var damaged = Start(service with
        {
            Vehicles = [service.Vehicles[0] with { Conditions = [new(root, 1)] }, service.Vehicles[1]],
            Actors = [actor with { CanUsePayload = false, CanDrive = false }, other]
        });
        damaged.RunToEnd();
        Check.That(damaged.Jobs is [{ Stage: WorkStage.Completed }] && damaged.Machines[0].Drive &&
            damaged.PartState(vehicle, root).Durability == carrier.Design.Root.Profile.Resistance.Durability,
            "The same repair restores a damaged carrier whose load was never applied.");

        using var swapped = Start(service with
        {
            Stock = [new(spare, board, "запас", StockKind.Module,
                Spare: new("Смена", WorkOrder.Model(carrier, device.Id), device.Profile.Resistance.Durability))],
            WorkOrders = [new("Обмен", site, vehicle, device.Id, WorkKind.Replace, 1_000_000, spare)],
            Deliveries = [new(0, actor.Actor, new("1", board, spare, vehicle))]
        });
        swapped.RunToEnd();
        Check.That(swapped.PartState(vehicle, device.Id).Serial == "Смена" && swapped.Machines[0].Charges == 1 &&
            swapped.Events.Single(e => e.Kind == "effect.interrupted").Detail.Contains("Замена"),
            "A replacement cannot inherit the removed device's already accepted conditional use.");
    }
}
