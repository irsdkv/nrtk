namespace Nrtk;

static class SideViewChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        string catalog = Read("catalog.json");
        using var first = Episode.Load(catalog, Read("pass.json"));
        Check.That(first.ResearchSide("Север") is { Objective.Vehicles: ["Атлас"], Marks.IsEmpty: true,
                Stock.Balances.IsEmpty: true } && first.View("Альфа").Marks.IsEmpty,
            "A side without a board has its opening objective and no shared reports.");

        var service = Scenario.Read<Scenario>(Read("service.json"));
        var scenario = service with
        {
            Boards = [.. service.Boards.Select(b => b with
                { Grants = [new(b.Side == "Север" ? "Снабженец С" : "Снабженец Ю", "Путь", true, true, true)] })]
        };
        using var battle = Episode.Load(catalog, Scenario.Write(scenario));
        foreach (string suffix in new[] { "С", "Ю" })
        {
            string actor = "Снабженец " + suffix;
            Check.That(battle.EditMark(actor, new("Путь", "Мост", 0, new(10, 15), suffix, 0, 2)) &&
                battle.RequestStock(actor, new("Бак", "Склад " + suffix, "Топливо " + suffix, "Зарядная " + suffix, 30)) == null,
                "Both local warehouses must accept independently numbered records.");
        }
        var before = battle.Snapshot();
        var north = battle.ResearchSide("Север");
        var south = battle.ResearchSide("Юг");
        Check.That(north.Marks is [{ Text: "С", Version: 1 }] && south.Marks is [{ Text: "Ю", Version: 1 }] &&
            north.Stock.Requests is [{ Order.Warehouse: "Склад С" }] && south.Stock.Requests is [{ Order.Warehouse: "Склад Ю" }] &&
            north.Stock.Balances.Length > 0 && south.Stock.Balances.Length > 0 &&
            north.Stock.Balances.All(b => b.Item.Warehouse == "Склад С") &&
            south.Stock.Balances.All(b => b.Item.Warehouse == "Склад Ю") &&
            north.Stock.Destinations.IsEmpty && south.Stock.Destinations.IsEmpty &&
            north.Objective.Side == north.Side && south.Objective.Side == south.Side &&
            battle.View("Снабженец С").Marks.IsEmpty && battle.View("Снабженец Ю").Marks.IsEmpty && battle.Snapshot() == before,
            "The researcher sees each service separately. A side read must not deliver publications or alter history.");

        Check.That(battle.ReadMarks("Снабженец С", "Путь") && battle.View("Снабженец С").Marks.Length == 1 &&
            battle.EditMark("Снабженец С", new("Путь", "Мост", 1, default, "", 0, 0, Delete: true)),
            "Retain a personal copy while deleting its shared version.");
        using var continued = Episode.Resume(battle.Snapshot());
        Check.That(continued.ResearchSide("Север").Marks.IsEmpty && continued.ResearchSide("Юг").Marks.Length == 1 &&
            continued.View("Снабженец С").Marks.Length == 1 && north.Marks.Length == 1,
            "A stale private copy must not reappear as a shared report on reload.");
        using var player = Episode.Load(catalog, Scenario.Write(scenario with { PlayerSide = "Север" }));
        foreach (string side in new[] { "Север", "Юг" })
        {
            try { player.ResearchSide(side); }
            catch (InvalidOperationException) { continue; }
            throw new Exception("A player cannot open either research side, including its own.");
        }
    }
}
