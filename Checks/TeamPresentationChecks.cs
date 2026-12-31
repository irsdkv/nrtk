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
            TeamPresentation.For(null).Marker == TeamMarker.Neutral,
            "Exact custom keys and geographic or authored names stay untouched; an unknown side is neutral.");

        string CustomKey(string key) => key == "Север" ? "Янтарь" : "Лазурь";
        var custom = original with
        {
            Actors = [.. original.Actors.Select(a => a with { Side = CustomKey(a.Side) })],
            Goals = [.. original.Goals.Select(g => g with { Side = CustomKey(g.Side) })],
            PlayerSide = "Лазурь", EndWhen = "Янтарь"
        };
        var expected = custom.Goals.ToDictionary(g => g.Side,
            g => TeamPresentation.For(g.Side, custom.Goals.Select(x => x.Side)));
        Check.That(expected.Values.All(s => s.Marker != TeamMarker.Neutral) &&
            expected.Values.Select(s => s.Marker).Distinct().Count() == 2 &&
            expected.Values.Select(s => s.ColorHex).Distinct().Count() == 2,
            "Two known authored teams retain their names and receive distinct color and shape identities.");
        foreach (var plan in new[] { custom, custom with { Goals = [.. custom.Goals.Reverse()] } })
        {
            string source = Scenario.Write(plan);
            using var battle = Episode.Load(Read("catalog.json"), source);
            using var restored = Episode.Resume(battle.Snapshot());
            var sides = restored.Scenario.Goals.Select(g => g.Side).ToArray();
            foreach (var machine in restored.Machines)
                Check.That(TeamPresentation.For(machine.Side, sides) == expected[machine.Side],
                    "Research map identities stay attached to the same team after reversing goals and restoring.");
            foreach (var actor in plan.Actors)
            {
                string side = restored.View(actor.Actor).Assignment!.Side;
                Check.That(TeamPresentation.For(side, sides) == expected[side],
                    "An actor's marker uses the same team identity as the researcher, without changing perspective.");
            }
            Check.That(Scenario.Write(restored.Scenario) == source,
                "Presentation must not rewrite custom side keys, scenario order or saved player identity.");
        }
        Check.That(TeamPresentation.For(null, expected.Keys).Marker == TeamMarker.Neutral &&
            TeamPresentation.For("Неопознанный", expected.Keys).Marker == TeamMarker.Neutral &&
            TeamPresentation.For("Север", ["Лазурь", "Север"]) == TeamPresentation.For("Север") &&
            TeamPresentation.For("Лазурь", ["Лазурь", "Север"]).Marker != TeamPresentation.For("Север").Marker &&
            TeamPresentation.PlayerRole("Юг") == "Синие" && TeamPresentation.PlayerRole("Лазурь") == "Лазурь" &&
            TeamPresentation.PlayerRole(null) == "Исследователь",
            "Unknown contacts stay neutral; built-in identity remains fixed beside a custom team; save cards use display roles.");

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
