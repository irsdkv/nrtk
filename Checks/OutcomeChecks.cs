using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nrtk;

static class OutcomeChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        string catalog = Read("catalog.json");
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var original = scenario.Vehicles[0];
        var spare = original with { Vehicle = "Дубль", Side = "Север", Start = new(new(40, 80), 0), Charges = 0 };
        var damaged = original with { Conditions = [new("payload", 0)] };
        var goal = scenario.Goals[0] with { RadiusM = 100, Vehicles = [original.Vehicle, spare.Vehicle] };
        var setup = scenario with { DurationUs = 500_000, Mode = DecisionMode.Comparison,
            Vehicles = [damaged, spare, scenario.Vehicles[1]], Goals = [goal, scenario.Goals[1]] };
        Episode Run(Scenario s)
        {
            var battle = Episode.Load(catalog, Scenario.Write(s));
            battle.RunToEnd();
            return battle;
        }

        using var failed = Run(setup);
        var library = Scenario.Read<Catalog>(catalog);
        var originalBuild = library.ForScenario(setup).Builds.First();
        var substitute = originalBuild with { ComputeSlots = originalBuild.ComputeSlots + 1 };
        Check.That(failed.MatchesBuilds(library) && !failed.MatchesBuilds(new(2, [])) &&
            !failed.MatchesBuilds(new(2, [substitute])),
            "Opening a trial in setup requires the actual build, not merely its name and version.");
        var cases = failed.ResearchResults().Candidates;
        var result = failed.Results[0];
        Check.That(!result.Achieved && cases is [
                { Vehicle: "Атлас", InArea: true, Problem: "Устройство выведено из строя" },
                { Vehicle: "Дубль", InArea: true, Problem: "Заряды закончились" },
                { Vehicle: "Вега", InArea: false }] &&
            result.Reason.Contains("«Атлас» — Устройство выведено из строя") &&
            result.Reason.Contains("«Дубль» — Заряды закончились"),
            "A second failure must not overwrite the first vehicle's diagnosis.");
        using var reordered = Run(setup with { Vehicles = [spare, damaged, scenario.Vehicles[1]] });
        Check.That(reordered.Results.SequenceEqual(failed.Results) && reordered.ResearchResults().Candidates.SequenceEqual(cases),
            "The roster order must not determine an outcome's reason.");

        var success = setup with { EndWhen = goal.Side, Vehicles = [original, spare, scenario.Vehicles[1]] };
        using var early = Run(success);
        Check.That(early.EndedEarly && early.NowUs == 0 && early.Results[0].Achieved &&
            early.ResearchResults().Candidates is [{ Achieved: true }, { Achieved: false }, { Achieved: false }],
            "One eligible vehicle wins immediately without discarding the others' assessments.");
        using var player = Run(success with { PlayerSide = "Юг" });
        using var loaded = Episode.Resume(player.Snapshot());
        using var restart = loaded.Restart();
        restart.RunToEnd();
        Check.That(player.Results is [{ Side: "Юг", Achieved: false, Reason: "Причина не установлена" }] &&
            loaded.Results.SequenceEqual(player.Results) && loaded.Events.SequenceEqual(early.Events) &&
            restart.Snapshot() == player.Snapshot() && loaded.Snapshot() == player.Snapshot(),
            "The player's public outcome does not change the underlying early goal, journal or restart.");
        foreach (var run in new[] { failed, player })
        {
            var saved = JsonNode.Parse(run.Snapshot())!;
            saved["Results"]![0]!["Reason"] = "Неизвестно";
            try { using var invalid = Episode.Resume(saved.ToJsonString()); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Reject a replacement reason for an actual outcome, even in a player archive.");
        }

        var service = Scenario.Read<Scenario>(Read("service.json"));
        using var offMap = Run(service with { DurationUs = 500_000, Goals = [
            service.Goals[0] with { Vehicles = ["Резерв С"] }, service.Goals[1]] });
        Check.That(offMap.ResearchResults().Candidates.First() is
            { Vehicle: "Резерв С", Present: false, InArea: false, Achieved: false },
            "An eligible reserve counts as absent even if it has a scheduled placement.");
        CheckJobs(catalog, Scenario.Read<Scenario>(Read("communications.json")));
    }

    private static void CheckJobs(string catalog, Scenario scenario)
    {
        foreach (bool deploy in new[] { false, true })
        {
            using var run = Episode.Load(catalog, Scenario.Write(scenario with { DurationUs = 500_000 }));
            string part = deploy ? "node-3" : "node-2";
            var id = run.RequestNode("Связист", new(part, deploy));
            run.RunToEnd();
            using var loaded = Episode.Resume(run.Snapshot());
            var report = loaded.ResearchResults();
            var job = report.NodeJobs.Single();
            Check.That(job.Vehicle == "Резерв" && job.Part == part && job.Deploy == deploy &&
                Message.Number(job.CommandId) == id && job.RemainingUs == (deploy ? 2_500_000 : 500_000) &&
                report.NodeJobs.SequenceEqual(run.ResearchResults().NodeJobs),
                "Unfinished switches and deployments retain their exact command and remaining work after reload.");
            foreach (Action<Stream> export in new Action<Stream>[] { loaded.WriteReport, loaded.WriteSummary })
            {
                using var output = new MemoryStream();
                export(output);
                using var json = JsonDocument.Parse(output.ToArray());
                Check.That(json.RootElement.GetProperty("NodeJobs")[0].Deserialize<NodeJob>() == job &&
                    json.RootElement.GetProperty("Candidates").Deserialize<CandidateResult[]>()!.SequenceEqual(report.Candidates),
                    "Both research exports must carry the same assessments and unfinished work.");
            }
        }
    }
}
