namespace Nrtk;

static class ContestPresetChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var supplied = Scenario.Read<Catalog>(Read("catalog.json"));
        var personal = supplied.Builds[0] with { Id = "Парк · Флюорит" };
        var catalog = FieldCatalog.Extend(supplied, new(2, [personal]));

        Episode Start(string? player, BattleKind kind = BattleKind.Position)
        {
            var plan = ContestPresets.Create(pass, catalog, kind, player).ExplicitControl();
            Check.That(plan.Vehicles[0].BuildId != personal.Id && pass.Contest == null &&
                pass.Vehicles[0].BuildId == "Гранит", "Use the bundled version even after a collision, leaving classic intact.");
            return Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
        }

        using var baseline = Start(null);
        baseline.RunToEnd();
        Check.That(baseline.Results is [{ Achieved: true }, { Achieved: false }] &&
            baseline.EndedEarly && baseline.NowUs > 25_000_000 && baseline.Contest?.HeldUs == 15_000_000,
            "The reference pair plays through the approach and a full capture with time for a player decision.");

        using var defense = Start("Юг");
        defense.Advance(10);
        defense.SetDirective("Бета", new("К точке 82 80"));
        defense.RunToEnd();
        Check.That(defense.Results is [{ Side: "Юг", Achieved: true }] && !defense.EndedEarly &&
            defense.Events.Count(e => e.Kind == "position") >= 2 && defense.Contest?.HeldUs == 0,
            "A defender redirect in the same encounter interrupts the capture and holds until the deadline.");

        using var attack = Start("Север");
        attack.Advance(10);
        attack.SetDirective("Альфа", new("Без воздействия"));
        attack.RunToEnd();
        Check.That(attack.Results is [{ Side: "Север", Achieved: false }] && !attack.EndedEarly,
            "Without action by the attacker the defender can deny control.");


        using var target = Start(null, BattleKind.Elimination);
        target.RunToEnd();
        var platform = target.Inspect("Вега");
        Check.That(target.EndedEarly && target.NowUs > 20_000_000 && target.Results[0].Achieved &&
            platform.Damage.Parts[platform.Design.Root.Id].Durability == 0,
            "The elimination encounter allows time for a decision and reaches actual platform destruction.");

        using var survive = Start("Юг", BattleKind.Elimination);
        survive.Advance(10);
        survive.SetDirective("Бета", new("К точке 78 80"));
        survive.RunToEnd();
        var survivor = survive.Inspect("Вега");
        Check.That(survive.Results is [{ Side: "Юг", Achieved: true }] && !survive.EndedEarly &&
            !survive.Machines.Single(m => m.Vehicle == "Вега").Drive &&
            survivor.Damage.Parts[survivor.Design.Root.Id].Durability > 0,
            "Changing the route can preserve the platform even if the drive fails.");
    }
}
