namespace Nrtk;

static class WorkChecks
{
    public static void Run()
    {
        const string v = "Атлас", other = "Гараж", board = "Склад", side = "Север", actor = "Альфа";
        const string battery = "battery", kit = "Комплект", replacement = "Запас", site = "Пост";
        const long second = 1_000_000;
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var catalog = Read("catalog.json");
        var build = Scenario.Read<Catalog>(catalog).Builds[0];
        var s = Scenario.Read<Scenario>(Read("pass.json"));
        var spare = new Spare("Смена", WorkOrder.Model(build, battery), 9, 1_000_000_000.75m);
        var request = new StockOrder("2", board, replacement, other);
        s = s with
        {
            DurationUs = 12 * second,
            Vehicles = [s.Vehicles[0] with { Conditions = [new("camera", 0)] }, s.Vehicles[1],
                new(other, build.Id, build.Version, new(new(32, 85), 0))
                    { Side = side, Conditions = [new(battery, 0, EnergyUj: 20_000_000.25m)] }],
            Goals = [s.Goals[0] with { Vehicles = [v] }, s.Goals[1]],
            People = [new("Мастер", side, false, true, 0, 0)],
            WorkSites = [new(site, side, 2)],
            WorkOrders = [new("Осмотр", site, v, "camera", WorkKind.Inspect, second),
                new("Ремонт", site, v, "camera", WorkKind.Repair, 2 * second, kit),
                new("Обмен", site, other, battery, WorkKind.Replace, 2 * second, replacement)],
            Actors = [.. s.Actors.Select(a => a with { Local = true, CanDrive = false, CanUsePayload = false })],
            Terminals = [new(v, v, "radio", 4096, Addresses: [v, actor, board]),
                new("Вега", "Вега", "radio", 4096, Addresses: ["Вега", "Бета"]),
                new(other, other, "radio", 4096, Addresses: [other])],
            Boards = [new(side, board, [], [])],
            Permissions = [new(new(actor, PermissionKind.IssueStock, board, Scope: "запас"))],
            Stock = [new(kit, board, "запас", StockKind.Consumable),
                new(replacement, board, "запас", StockKind.Battery, Spare: spare)],
            SupplyRoutes = [new(board, v, true, 1, second, second), new(board, other, true, 1, second, second)],
            Deliveries = [new(0, actor, new("1", board, kit, v)), new(0, actor, request)]
        };
        using var battle = Episode.Load(catalog, Scenario.Write(s));
        var old = battle.PartState(other, battery);
        var serial = battle.PartState(v, "camera").Serial;
        battle.Advance(3);
        Check.That(battle.Jobs is [{ Stage: WorkStage.Waiting }, { Stage: WorkStage.Working },
            { Stage: WorkStage.Waiting, Reason: "Нет свободного техника на время работы" }] &&
            battle.Inventory.Requests.All(r => r.Stage == StockStage.Arrived) &&
            !battle.Machines.Single(m => m.Vehicle == other).Camera,
            "A failed inspection yields to the repair. Delivery alone cannot bypass a busy worker.");
        using var resumed = Episode.Resume(battle.Snapshot());
        battle.RunToEnd();
        resumed.RunToEnd();
        Check.That(resumed.Jobs.SequenceEqual(battle.Jobs) && resumed.Jobs.All(j => j.Stage == WorkStage.Completed) &&
            resumed.Events.SequenceEqual(battle.Events), "Resume preserves work timing and the exact event sequence.");
        Check.That(resumed.PartState(v, "camera").Serial == serial &&
            resumed.PartState(v, "camera").Durability == build.Design.Get("camera").Profile.Resistance.Durability &&
            resumed.Inventory.Requests.Single(r => r.Order.Item == kit) is { Stage: StockStage.Used, Remaining: 0 },
            "Repair keeps the same part and consumes the delivered material only once.");
        using var settled = Episode.Resume(resumed.Snapshot());
        Check.That(settled.Inventory.Requests.Single(r => r.Order.Item == replacement).Stage == StockStage.Returned &&
            settled.Inventory.Balances.Single(b => b.Item.Id == replacement).Item.Spare == old &&
            settled.PartState(other, battery) is { Serial: "Смена", Durability: 9, EnergyUj: > 0 and < 1_000_000_000.75m } &&
            settled.Machines.Single(m => m.Vehicle == other).Camera,
            "A single swap restores power and returns the original damaged cell unchanged.");

        using var cancelled = Episode.Load(catalog, Scenario.Write(s with
        {
            Deliveries = [.. s.Deliveries, new(6 * second, actor, request with { Cancel = true })]
        }));
        cancelled.RunToEnd();
        Check.That(cancelled.Jobs.Last().Stage == WorkStage.Cancelled &&
            cancelled.PartState(other, battery) == old && cancelled.People.Single(p => p.Id == "Мастер").Job == null &&
            cancelled.Inventory.Balances.Single(b => b.Item.Id == replacement) is { Free: 1 } returned &&
            returned.Item.Spare == spare, "Returning a spare while work is active releases the worker and prevents exchange.");
    }
}
