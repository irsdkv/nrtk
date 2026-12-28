namespace Nrtk;

static class EliminationChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        string catalog = Read("catalog.json");
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var attack = pass.Goals[0];
        var defense = pass.Goals[1] with { Center = pass.Vehicles[0].Start.Position, RadiusM = 4 };
        var plan = pass with
        {
            Contest = new(BattleKind.Elimination), EndWhen = attack.Side, Mode = DecisionMode.Comparison,
            Goals = [attack, defense], DurationUs = 6_000_000,
            Actors = [.. pass.Actors.Select(a => a with { Charter = "Жди" })]
        };
        var endurance = plan with { Contest = new(BattleKind.Endurance, 2), Budget = new(defense.Side, 1_000_000) };
        var service = Scenario.Read<Scenario>(Read("service.json"));
        var reserve = service with
        {
            Contest = plan.Contest, EndWhen = service.Goals[1].Side,
            Goals = [service.Goals[0] with { Vehicles = ["Резерв С"] }, service.Goals[1]]
        };
        foreach (var invalid in new[] { reserve, plan with { Contest = new(BattleKind.Elimination, 1) },
                     endurance with { Budget = null }, endurance with { Budget = new(attack.Side, 1_000_000) } })
        {
            try { using var rejected = Episode.Load(catalog, Scenario.Write(invalid)); }
            catch (InvalidDataException) { continue; }
            throw new Exception("No hidden reserves, time-to-capture in elimination, or absent/misdirected endurance budget.");
        }

        Episode Run(Scenario scenario)
        {
            var battle = Episode.Load(catalog, Scenario.Write(scenario));
            battle.RunToEnd();
            return battle;
        }
        var attacker = plan.Vehicles[0];
        var defender = plan.Vehicles[1];
        var wreck = defender with { Conditions = [new("hull", 0)] };
        var intact = defender with { Vehicle = "Запасной", Side = defense.Side, Start = new(new(40, 80), 0),
            Conditions = [new("drive", 0), new("payload", 0), new("hull", OutageUntilUs: 8_000_000)] };
        var group = plan with { Vehicles = [attacker, wreck, intact],
            Goals = [attack, defense with { Vehicles = [wreck.Vehicle, intact.Vehicle] }] };
        using var survived = Run(group);
        using var destroyed = Run(group with { Goals = [attack, defense with { Vehicles = [wreck.Vehicle] }] });
        using var initial = Episode.Resume(destroyed.Snapshot());
        Check.That(survived.Results is [{ Achieved: false }, { Achieved: true }] && !survived.EndedEarly &&
            survived.ActorResult("Альфа") is { Objective.Contest.Kind: BattleKind.Elimination, Evidence: [], Changes: [] } &&
            survived.Events.All(e => e.Kind != "position" && e.Change == null) &&
            destroyed.NowUs == 0 && destroyed.Results is [{ Achieved: true }, { Achieved: false }] &&
            initial.Snapshot() == destroyed.Snapshot(),
            "Count only listed roots. Outage or equipment loss is not platform destruction. No area evidence in elimination.");

        using var occupied = Run(endurance with { PlayerSide = attack.Side });
        using var defended = Run(endurance with { Goals = [attack, defense with { Center = defender.Start.Position }] });
        Check.That(occupied.Results is [{ Achieved: true }] && occupied.NowUs == 2_000_000 &&
            occupied.CaptureHistory("Альфа") is [{ Stage: CaptureStage.Started }, { Stage: CaptureStage.Completed }] &&
            occupied.Machines.All(m => m.Drive) && defended.Results[1].Achieved && !defended.EndedEarly,
            "Endurance can end by capture despite an intact defender. Budget ownership is independent of perspective.");

        foreach (var contest in new[] { plan, endurance })
        {
            var setup = contest with
            {
                PlayerSide = attack.Side, Goals = [attack, defense with { Center = new(80, 80) }],
                Vehicles = [attacker, defender with { Start = new(new(54, 80), Math.PI) }],
                Actors = [plan.Actors[0], pass.Actors[1] with
                    { Local = true, Destination = new(44, 80), CanUsePayload = false }],
                Sites = [new("Участок", SiteKind.Trap, new(new(49, 80), .5, 1), new(100, 0))]
            };
            using var battle = Episode.Load(catalog, Scenario.Write(setup));
            battle.Advance(1);
            using var continued = Episode.Resume(battle.Snapshot());
            battle.RunToEnd();
            continued.RunToEnd();
            using var done = Episode.Resume(continued.Snapshot());
            Check.That(battle.EndedEarly && battle.NowUs == battle.Events.Single(e => e.Kind == "hazard").TimeUs &&
                battle.Results is [{ Achieved: true }] && battle.Contest?.HeldUs == 0 &&
                done.CaptureHistory("Альфа").Length == 0 &&
                !Scenario.Write(battle.Results).Contains(defender.Vehicle) && done.Snapshot() == battle.Snapshot(),
                "Destruction ends either contest at the world event without exposing the hidden victim.");
        }
    }
}
