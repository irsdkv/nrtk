namespace Nrtk;

static class MatchRosterChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var position = CompetitiveMatches.Position(pass, catalog, "Юг");
        var red = MatchRoster.Read(position, "Север");
        var blue = MatchRoster.Read(position, "Юг");
        Check.That(red is { Deployed: 12, Reserve: 1 } && blue is { Deployed: 12, Reserve: 1 } &&
            red.Scoring.Length == 5 && blue.Scoring.SequenceEqual(["Вега"]) &&
            MatchRoster.Stored(position, position.Vehicles.Single(v => v.Vehicle == "Базис")),
            "The initial briefing separates deployed machines, finite reserve and the actual scoring group; cover is not promoted into the goal.");
        var changed = position with { Goals = [.. position.Goals.Select(g => g.Side == "Юг" ? g with { Vehicles = ["Иней"] } : g)] };
        Check.That(MatchRoster.Read(changed, "Юг").Scoring.SequenceEqual(["Иней"]) &&
            MatchRoster.Read(position, "Юг").Scoring.SequenceEqual(["Вега"]),
            "Current scenario selection owns the briefing facts; changing it does not alter an earlier prepared plan.");
        var flag = CompetitiveMatches.Flag(pass, catalog, null);
        Check.That(MatchRoster.Read(flag, "Север").Scoring.SequenceEqual(["Лоток", "Борт"]) &&
            MatchRoster.Read(flag, "Юг").Scoring.SequenceEqual(["Застава", "Заслон"]),
            "The flag roster identifies couriers and guards rather than all ground support or an imagined single Atlas/Vega pair.");
        var elimination = CompetitiveMatches.Elimination(pass, catalog, "Юг");
        Check.That(MatchRoster.Read(elimination, "Север") is { Deployed: 15, Reserve: 4 } &&
            MatchRoster.Read(elimination, "Юг") is { Deployed: 15, Reserve: 2 } eliminated &&
            eliminated.Scoring.SequenceEqual(["Парус", "Караван"]) &&
            eliminated.Scoring.All(id => !MatchRoster.Stored(elimination, elimination.Vehicles.Single(v => v.Vehicle == id))),
            "The city entry identifies only the two protected initial hulls; purchased support reserves are not replacement targets.");
        var endurance = PreparedEndurance.Create(pass, catalog, "Юг");
        Check.That(MatchRoster.Read(endurance, "Юг") is { Deployed: 12, Reserve: 4, Scoring.Length: 10 } &&
            MatchRoster.Read(endurance, "Север") is { Deployed: 12, Reserve: 60 },
            "The economy entry shows paid active support and reserve separately from the protected platforms.");
    }
}
