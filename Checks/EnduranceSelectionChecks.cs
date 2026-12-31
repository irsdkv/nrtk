namespace Nrtk;

static class EnduranceSelectionChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var selection = new EnduranceSelection(PreparedEndurance.DefaultDefenders(catalog));
        var (plan, before) = selection.Estimate(pass, catalog);
        var protectedIds = plan.Goals.Single(g => g.Side == plan.Budget!.Side).Vehicles!;
        long platforms = before.Lines.Where(l => protectedIds.Contains(l.Item)).Sum(l => l.Amount);
        Check.That(selection.Attackers == 72 && plan.Vehicles.Length == 88 && before.Total > platforms && before.Affordable,
            "The quick roster prices all purchased support and service, not just the visible defending platforms.");
        var longMatch = selection with { Minutes = 180 };
        var chosenOpponent = longMatch with { AttackerCount = 12 };
        Check.That(longMatch.Attackers == 192 && chosenOpponent.Attackers == 12 &&
            (chosenOpponent with { Minutes = 60 }).Attackers == 12,
            "Default opposition follows duration, while a deliberately chosen finite opponent survives duration changes.");
        var largest = selection with { AttackerCount = selection.MaximumAttackers };
        Check.That(largest.Prepare(pass, catalog).Vehicles.Length == PreparedEndurance.MaxMachines,
            "The selectable upper bound includes both sides and the six supporting machines.");
        var custom = selection.Defenders[0] with { Id = "Моя платформа", Version = 2, Origin = null };
        var library = catalog with { Builds = [.. catalog.Builds, custom] };
        var replacement = selection with { Defenders = [custom, .. selection.Defenders.Skip(1)] };
        var (after, changed) = replacement.Estimate(pass, library);
        Check.That(after.Vehicles[0] is { BuildId: "Моя платформа", Version: 2 } && changed.Total == before.Total &&
            plan.Vehicles[0].BuildId != "Моя платформа" && PreparedEndurance.DefenseOptions(library).Contains(custom),
            "A valid custom saved version needs no origin label and replaces only its chosen slot without mutating the previous match.");
        var expensive = PreparedEndurance.DefenseOptions(catalog).OrderByDescending(b => Prices.Quote(b).Total).First();
        var unaffordable = selection with { Defenders = Enumerable.Repeat(expensive, 16).ToArray() };
        Check.That(!unaffordable.Estimate(pass, catalog).Quote.Affordable,
            "An over-budget choice remains available for quotation and correction; it never raises the cap.");
    }
}
