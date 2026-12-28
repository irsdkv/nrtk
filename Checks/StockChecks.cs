namespace Nrtk;

static class StockChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        const string issuer = "Альфа", depot = "Склад", destination = "Атлас";
        var right = new PermissionKey(issuer, PermissionKind.IssueStock, depot, Scope: "запас");
        var pack = new Spare("Б-2", "батарея", 10, 100);
        var s = Scenario.Read<Scenario>(Read("pass.json")) with
        {
            Boards = [new("Север", depot, [], [])],
            Permissions = [new(right)],
            People = [new("Мастер", "Север", false, true, .5, .3)],
            Stock = [new("запчасть", depot, "запас", StockKind.Battery, Spare: pack),
                new("топливо", depot, "запас", StockKind.Fuel, 8),
                new("Мастер", depot, "запас", StockKind.Person)]
        };
        var catalog = Scenario.Read<Catalog>(Read("catalog.json"));
        Stock.Validate(s, catalog);
        try
        {
            Stock.Validate(s with { People = [s.People[0] with { Technician = false, Operator = true }] }, catalog);
            throw new Exception("An operator without an actor cannot serve as a reserve technician.");
        }
        catch (InvalidDataException) { }
        using var journal = new Journal();
        bool canIssue = true;
        var staff = new Staff(s, journal, () => 0, ["Мастер"]);
        Stock Ledger() => new(s, catalog, key => canIssue && key == right, staff, journal, () => 0, (_, _) => true);
        var stock = Ledger();
        var order = new StockOrder("А", depot, "топливо", destination, 6);
        stock.Refresh();
        var input = stock.View(issuer);
        Check.That(stock.Apply("Бета", order) != null && stock.Apply(issuer, order with { Recipient = "Вега" }) != null &&
            stock.Apply(issuer, order) == null && stock.Apply(issuer, order) == null &&
            stock.Apply(issuer, order with { Quantity = 1 }) != null &&
            stock.Apply(issuer, order with { Id = "Б", Quantity = 3 }) != null &&
            stock.Inventory.Balances[1] is { Stored: 8, Reserved: 6, Free: 2 } && input.Balances[1].Free == 8,
            "Only one matching reservation can hold the same stock. Its frozen input keeps the previous balance.");
        stock.Prepare(order.Key);
        canIssue = false;
        Check.That(!stock.Issue(order.Key) && stock.Apply(issuer, order with { Cancel = true }) != null,
            "Revocation blocks physical issue and withdrawal at the warehouse.");
        canIssue = true;
        stock.Issue(order.Key);
        stock.Arrive(order.Key);
        stock.Use(order.Key, 2);
        stock.Apply(issuer, order with { Cancel = true });
        var resumed = Ledger();
        resumed.Restore(Scenario.Read<Stock.State>(Scenario.Write(stock.Save())), []);
        Check.That(resumed.Inventory == stock.Inventory && resumed.View(issuer) == stock.View(issuer) &&
            resumed.Inventory.Balances[1].Stored == 2 && resumed.Find(order.Key)?.Stage == StockStage.Returning,
            "Cancellation in transit does not move anything back onto the shelf.");
        resumed.Return(order.Key);
        resumed.Apply(issuer, order);
        Check.That(resumed.Inventory.Balances[1].Free == 6 && resumed.Requests.Count() == 1,
            "Only the unspent remainder returns and retrying a completed request cannot reserve it again.");

        var swap = new StockOrder("В", depot, "запчасть", destination);
        var used = new Spare(Spare.OriginalSerial(destination, "battery"), pack.Model, 2, 17, 8_000_000);
        resumed.Apply(issuer, swap);
        resumed.Prepare(swap.Key);
        resumed.Issue(swap.Key);
        resumed.Arrive(swap.Key);
        var incoming = resumed.Exchange(swap.Key, used);
        resumed.Return(swap.Key);
        Check.That(incoming == pack && resumed.Inventory.Balances[0] is { Free: 1 } returned && returned.Item.Spare == used,
            "Exchanging the module returns the actual removed serial, damage, remaining charge and outage.");

        var person = new StockOrder("Г", depot, "Мастер", destination);
        resumed.Apply(issuer, person);
        resumed.Prepare(person.Key);
        resumed.Apply(issuer, person with { Cancel = true });
        Check.That(staff.Available("Мастер") && resumed.Inventory.Balances[2].Free == 1,
            "Cancelling during preparation releases the same person and the reservation.");
        person = person with { Id = "Д" };
        resumed.Apply(issuer, person);
        resumed.Prepare(person.Key);
        resumed.Issue(person.Key);
        resumed.Arrive(person.Key);
        resumed.Ready(person.Key);
        Check.That(staff.View().Single(p => p.Id == person.Item) is { Vehicle: destination, InStock: false },
            "The person physically joins the recipient only on clearance.");
        resumed.Apply(issuer, person with { Cancel = true });
        Check.That(!staff.CanReturn(person.Item) && !staff.Available(person.Item),
            "An inbound person is neither available on site nor in warehouse stock.");
        resumed.Depart(person.Key);
        resumed.Return(person.Key);
        Check.That(staff.Available(person.Item) && staff.View().Single(p => p.Id == person.Item).Fatigue == .5,
            "A return to reserve does not reset the same person's fatigue.");
    }
}
