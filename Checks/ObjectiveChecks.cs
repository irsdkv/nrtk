namespace Nrtk;

static class ObjectiveChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        string catalog = Read("catalog.json");
        var first = Scenario.Read<Scenario>(Read("pass.json"));
        using var battle = Episode.Load(catalog, Scenario.Write(first with
        {
            PlayerSide = "Север", Mode = DecisionMode.Comparison,
            Environment = first.Environment with { StartSecond = 86_399 }
        }));
        var view = battle.View("Альфа");
        Check.That(view is { Map: { MapId: Terrain.Id, DurationUs: 60_000_000 },
                Objective: { Side: "Север", Center: { X: 80, Y: 80 }, RadiusM: 25,
                    Function: FunctionKind.Payload, Vehicles: ["Атлас"], EndsOnSuccess: false } } &&
            view.Assignment!.Destination == new Point(61, 78) && view.Self == null &&
            view.Map.SecondOfDay(0) == 86_399 && view.Map.SecondOfDay(1_000_000) == 0,
            "The opening objective and map precede telemetry and do not replace the personal waypoint.");
        battle.Advance(2);
        using var loaded = Episode.Resume(battle.Snapshot());
        using var restart = loaded.Restart();
        var input = loaded.EventsFor(view.Actor).First(e => e.Kind == "decision").Input!;
        Check.That(input == view && restart.View(view.Actor) == view && loaded.View(view.Actor) == battle.View(view.Actor) &&
            input != (view with { Objective = null }) && input != (view with { Map = null }) &&
            !Scenario.Write(input).Contains("Heights"),
            "Frozen decisions pin the briefing through save and restart without embedding the terrain grid.");

        var command = Scenario.Read<Scenario>(Read("command.json"));
        var north = command.Goals[0] with { Vehicles = ["Атлас", "Глаз"] };
        using var team = Episode.Load(catalog, Scenario.Write(command with
            { Goals = [north, command.Goals[1]], EndWhen = north.Side }));
        Check.That(team.View("Штаб") is { Feeds.IsEmpty: true, Objective: { Vehicles: ["Атлас", "Глаз"], EndsOnSuccess: true } } &&
            team.View("Альфа").Objective?.Vehicles is ["Атлас"] && team.View("Борт").Objective?.Vehicles is ["Атлас"] &&
            team.View("Старший").Objective == null && team.View("Дозор").Objective == null &&
            team.View("Склад").Objective == null && team.View("Бета").Objective is { Vehicles: ["Вега"], EndsOnSuccess: false } &&
            command.Actors.All(a => team.View(a.Actor).Map == team.View("Штаб").Map),
            "A commander without feeds knows its side goal. Operators know only their own candidacy, observers no roster.");
        using var other = Episode.Load(catalog, Scenario.Write(command with
            { Goals = [north with { Vehicles = ["Глаз"] }, command.Goals[1]] }));
        Check.That(other.View("Альфа").Objective == null && other.View("Борт").Objective == null,
            "An unrelated assignment cannot reveal another machine's goal.");
        var authorized = command with
        {
            Actors = [.. command.Actors.Select(a => a.Actor == "Альфа" ? a with { ReceivePublicObjective = true } : a)],
            Goals = [north with { Vehicles = ["Глаз"] }, command.Goals[1]]
        };
        var edited = authorized with { Actors = [.. authorized.Actors.Select(a => a with { Division = "Копия" })] };
        var roundTrip = Scenario.Read<Scenario>(Scenario.Write(edited));
        Check.That(roundTrip.Actors.Single(a => a.Actor == "Альфа").ReceivePublicObjective &&
            !Scenario.Write(command).Contains("ReceivePublicObjective"),
            "Preparation edits and copies preserve the explicit optional brief grant; older plans omit it.");
        using var publicBrief = Episode.Load(catalog, Scenario.Write(roundTrip));
        publicBrief.Advance(2);
        using var publicResume = Episode.Resume(publicBrief.Snapshot());
        Check.That(publicBrief.View("Альфа").Objective is { Side: "Север", Vehicles.IsEmpty: true } &&
            publicResume.View("Альфа") == publicBrief.View("Альфа") &&
            publicResume.Scenario.Goals[0].Vehicles is ["Глаз"],
            "A public brief has no candidate roster and survives a save without changing referee admission.");
    }
}
