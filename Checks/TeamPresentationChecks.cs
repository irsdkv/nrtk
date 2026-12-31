namespace Nrtk;

static class TeamPresentationChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var original = Scenario.Read<Scenario>(Read("pass.json"));
        foreach (string alias in new[] { "Красные", "Синие" })
        {
            string key = TeamPresentation.ResolvePlayerSide(alias, original.Goals.Select(g => g.Side));
            var plan = original with { PlayerSide = key };
            using var battle = Episode.Load(Read("catalog.json"), Scenario.Write(plan));
            battle.RunToEnd();
            using var restored = Episode.Resume(battle.Snapshot());
            Check.That(restored.PlayerSide == key && Scenario.Write(restored.Scenario) == Scenario.Write(plan) &&
                restored.Results is [{ Side: var resultSide }] && resultSide == key && TeamPresentation.Name(key) == alias &&
                restored.Scenario.Actors.All(a => a.Side is "Север" or "Юг"),
                "A display alias must open and restore the same keyed player side without rewriting scenario identities.");
            var other = original.Actors.First(a => a.Side != key);
            var own = original.Actors.First(a => a.Side == key);
            Check.That(restored.ActorResult(own.Actor).Outcome.Side == key,
                "The aliased player retains access to its own actor's debrief.");
            try
            {
                restored.ActorResult(other.Actor);
                throw new Exception("A display alias must not grant the player another team's debrief.");
            }
            catch (InvalidOperationException) { }
        }

        Check.That(TeamPresentation.ResolvePlayerSide("Красные", ["Север", "Красные"]) == "Красные" &&
            TeamPresentation.ResolvePlayerSide("Синие", ["Дозор", "Север"]) == "Синие" &&
            TeamPresentation.Name("Северная роща") == "Северная роща" &&
            TeamPresentation.Name("Группа «Юг»") == "Группа «Юг»" &&
            TeamPresentation.For("Моя команда").Marker == TeamMarker.Neutral &&
            TeamPresentation.For(null).Marker == TeamMarker.Neutral,
            "Exact custom keys and geographic or authored names stay untouched; an unknown side is neutral.");

        var invalid = original with
        {
            Goals = [original.Goals[0] with { Function = FunctionKind.Mechanics }, original.Goals[1]]
        };
        try
        {
            using var rejected = Episode.Load(Read("catalog.json"), Scenario.Write(invalid));
            throw new Exception("An invalid goal still has to be rejected.");
        }
        catch (InvalidDataException error)
        {
            Check.That(error.Message.Contains("«Красные»") && !error.Message.Contains("Север"),
                "Goal validation identifies the same team by its display name without changing rejection behavior.");
        }
    }
}
