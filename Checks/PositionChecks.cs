using System.Text.Json.Nodes;

namespace Nrtk;

static class PositionChecks
{
    private sealed class Interrupt(bool repeat = false, int offCycle = 1) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) =>
            ValueTask.FromResult(new ProgramReply([new() { Command = new(FunctionKind.Drive, default)
                { Ground = call.Id.Cycle == offCycle || repeat && call.Id.Cycle % 2 == 1
                    ? GroundOrder.Off : GroundOrder.Stop } }], "Остановить привод"));
    }

    private sealed class Pending : IActorProgram
    {
        public readonly TaskCompletionSource<ProgramReply> Reply = new();
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) => new(Reply.Task);
    }

    private static void CheckFailedCapture(Scenario scenario, string catalog)
    {
        var spec = new ProgramSpec("external", "1", true, InitialMemory: "original");
        var actors = scenario.Actors.Select(a => a with { Program = spec }).ToArray();
        string actor = actors[0].Actor;
        foreach (var (capture, interval) in new[] { (1, 1), (1, 2), (2, 1) })
        {
            var setup = scenario with
            {
                Actors = actors, Contest = new(BattleKind.Position, capture), IntervalUs = interval * 1_000_000
            };
            using var battle = Episode.Load(catalog, Scenario.Write(setup));
            var failed = new Pending();
            var peer = new Pending();
            failed.Reply.SetException(new InvalidDataException("TestFailure"));
            battle.Bind(actor, failed);
            battle.Bind(actors[1].Actor, peer);
            battle.Advance(.5);
            Check.That(battle.Cycle.Status[0].Error == "TestFailure", "The failure must precede the victory.");
            battle.SetDirective(actor, new("Новое указание"));
            battle.RunToEnd();
            if (capture == 2)
            {
                battle.Advance(0);
                Check.That(battle.Cycle.TechnicalPause && battle.NowUs == 1_000_000 &&
                    battle.Events.Count(e => e.Kind == "program-error") == 1 && !battle.Finished,
                    "Without victory the same failure pauses once at the boundary.");
                continue;
            }

            Check.That(battle.EndedEarly && battle.NowUs == 1_000_000 && battle.Results[0].Achieved &&
                !battle.Cycle.TechnicalPause && battle.Events.Count(e => e.Kind == "call-discarded") == 2 &&
                !battle.Events.Any(e => e.Kind == "decision" || e.Request != null),
                "A pre-decision victory never waits for or applies the unfinished group.");
            string saved = battle.Snapshot();
            peer.Reply.SetException(new InvalidDataException("LateFailure"));
            using var loaded = Episode.Resume(saved);
            var error = loaded.Events.Single(e => e.Kind == "program-error");
            Check.That(error.Source == actor && error.Detail == "TestFailure" && error.TimeUs == loaded.NowUs &&
                error.Decision == new DecisionEvidence(1, 1, "original", null) && error.Input is { Brief.Directive: null } &&
                loaded.View(actor).Brief.Directive?.Text == "Новое указание" &&
                actors.All(a => loaded.EventsFor(a.Actor).All(e => e.Kind != "program-error")) &&
                loaded.Snapshot() == saved && battle.Snapshot() == saved,
                "Only the researcher retains the original failure and frozen input. Late faults cannot amend the archive.");
        }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        string catalog = Read("catalog.json");
        var first = Scenario.Read<Scenario>(Read("pass.json"));
        var north = first.Vehicles[0];
        var attack = first.Goals[0] with { Function = FunctionKind.Drive };
        var defense = first.Goals[1] with { Center = north.Start.Position, RadiusM = 5 };
        var scenario = first with
        {
            Contest = new(BattleKind.Position, 2), EndWhen = attack.Side, Mode = DecisionMode.Comparison,
            Goals = [attack, defense], DurationUs = 3_000_000,
            Actors = [.. first.Actors.Select(a => a with { Charter = "Жди" })]
        };
        Episode Start(Scenario plan) => Episode.Load(catalog, Scenario.Write(plan));
        foreach (var invalid in new[] { scenario with { EndWhen = null }, scenario with { Contest = new(BattleKind.Position) },
                     scenario with { Contest = new(BattleKind.Position, 4) } })
        {
            try { using var bad = Start(invalid); }
            catch (InvalidDataException) { continue; }
            throw new Exception("A contest requires an attacker and a feasible capture time.");
        }

        CheckFailedCapture(scenario, catalog);
        using var early = Start(scenario);
        Check.That(early.Contest is { HeldUs: 0 } && early.View("Альфа").Objective is
            { Contest: { Attacking: true, CaptureSeconds: 2 }, Vehicles: ["Атлас"] } brief &&
            brief.Center == defense.Center && early.View("Бета").Objective?.Contest?.Attacking == false,
            "The same public point and opposite roles are declared before telemetry, without a free tick.");
        Check.That(early.CaptureHistory("Альфа") is [{ TimeUs: 0, Stage: CaptureStage.Started }] &&
            early.CaptureHistory("Бета").SequenceEqual(early.CaptureHistory(null)) &&
            early.CaptureHistory("нет").Length == 0, "The public clock starts at zero for both declared roles.");
        using var observer = Start(scenario with
            { Actors = [scenario.Actors[0] with { Role = ActorRole.Observer }, scenario.Actors[1]] });
        Check.That(observer.CaptureHistory("Альфа").Length == 0 && observer.CaptureHistory(null).Length == 1,
            "A role without the objective does not acquire its timeline.");
        early.RunToEnd();
        Check.That(early.Results is [{ Achieved: true }, { Achieved: false }] && early.NowUs == 2_000_000 &&
            early.EndedEarly && early.Events.Count(e => e.Kind == "call-discarded") == 2 &&
            early.ResearchResults().Candidates.Length == 0,
            "The exact pre-decision win discards the simultaneous group. Classic candidates are not a contest result.");
        using var blocked = Start(scenario with { Goals = [attack, defense with { RadiusM = 130 }] });
        Check.That(blocked.ResearchPosition().Length == 0, "Only a finished contest has a final position.");
        blocked.RunToEnd();
        Check.That(!blocked.EndedEarly && blocked.Results is [{ Achieved: false }, { Achieved: true }] &&
            blocked.Contest?.HeldUs == 0, "Both sides in the point deny capture regardless of initial order.");
        Check.That(blocked.ResearchPosition() is [{ Achieved: true }, { Achieved: true }] &&
            early.ResearchPosition() is [{ Achieved: true }, { InArea: false }],
            "The researcher sees both sides in the same circle, independently of the verdict.");

        var build = Scenario.Read<Catalog>(catalog).Get("Гранит", 1);
        var wired = build with { Design = build.Design with
        {
            Connections = [.. build.Design.Connections.Select(c =>
                c.To == "drive" && c.Service == Service.Power ? c with { Line = "drive" } : c)]
        } };
        using var tied = Episode.Load(Scenario.Write(new Catalog(2, [wired])), Scenario.Write(scenario));
        tied.CutLine(north.Vehicle, "drive");
        using var reset = Episode.Resume(tied.Snapshot());
        Check.That(reset.CaptureHistory(null) is [{ TimeUs: 0, Stage: CaptureStage.Started },
            { TimeUs: 0, Stage: CaptureStage.Reset }], "A same-time reset retains both notices in order after restore.");
        Check.That(reset.Events.Last(e => e.Kind == "position").Detail.EndsWith("нет подходящих машин атаки"),
            "A disabled attacker inside the circle stops counting without implicating a defender.");

        // Neither machine moves. The defending drive recovers as the attacking drive either stops or stays on.
        foreach (bool both in new[] { false, true })
        {
            var drivers = first.Actors.Select(a => a with { Local = true, Program = new("switch", "1", true) }).ToArray();
            using var swap = Start(scenario with
            {
                Actors = drivers, Goals = [attack, defense with { RadiusM = 130, Function = FunctionKind.Drive }]
            });
            swap.Bind("Альфа", new Interrupt(offCycle: both ? 2 : 3));
            swap.Bind("Бета", new Interrupt());
            swap.RunToEnd();
            using var saved = Episode.Resume(swap.Snapshot());
            var stop = saved.Events.Last(e => e.Kind == "position");
            Check.That(stop is { TimeUs: 2_000_000, Audience: null } && stop.Source == attack.Side &&
                stop.Detail.Contains("нет подходящих машин атаки") == both &&
                stop.Detail.Contains("есть подходящая машина обороны") &&
                drivers.All(a => saved.EventsFor(a.Actor).All(e => e.Kind != "position") &&
                    saved.CaptureHistory(a.Actor) is [{ Stage: CaptureStage.Started }, { TimeUs: 2_000_000, Stage: CaptureStage.Reset }]),
                "Only the research journal explains the reset. Both actors keep the same public clock.");
        }
        foreach (bool cutAttacker in new[] { true, false })
        {
            var zone = defense with { RadiusM = cutAttacker ? 5 : 130, Function = FunctionKind.Drive };
            using var cut = Episode.Load(Scenario.Write(new Catalog(2, [wired])),
                Scenario.Write(scenario with { Goals = [attack, zone] }));
            cut.Advance(1);
            Check.That(cut.Contest?.HeldUs == (cutAttacker ? 1_000_000 : 0), "Start the cut with or without a contest.");
            cut.CutLine(cut.Machines[cutAttacker ? 0 : 1].Vehicle, "drive");
            using var recovered = Episode.Resume(cut.Snapshot());
            Check.That(cut.Contest?.HeldUs == 0 && recovered.Snapshot() == cut.Snapshot(),
                "A boundary intervention must reset or start the clock before an immediate checkpoint.");
            cut.RunToEnd();
            recovered.RunToEnd();
            Check.That(cut.Results[0].Achieved != cutAttacker && recovered.Snapshot() == cut.Snapshot(),
                "Cutting the defender starts capture immediately. Cutting the attacker prevents the old victory.");
        }

        var delayed = scenario with
        {
            Vehicles = [north with { Conditions = [new("drive", OutageUntilUs: 415_123)] }, first.Vehicles[1]],
            PlayerSide = defense.Side
        };
        using var run = Start(delayed);
        run.Advance(1);
        string snapshot = run.Snapshot();
        var forged = JsonNode.Parse(snapshot)!;
        forged["HeldSinceUs"] = 1_000_001;
        bool refused = false;
        try { using var broken = Episode.Resume(forged.ToJsonString()); }
        catch (InvalidDataException) { refused = true; }
        using var loaded = Episode.Resume(snapshot);
        using var restart = loaded.Restart();
        Check.That(refused && run.Contest?.HeldUs == 584_877 && loaded.View("Бета") == run.View("Бета") &&
            loaded.EventsFor("Бета").First(e => e.Kind == "decision").Input?.Objective?.Contest?.Progress.HeldUs == 0,
            "A checkpoint retains elapsed time and the older frozen role separately. Reject a future opening time.");
        run.Paused = true;
        run.Advance(15);
        run.Paused = false;
        run.Speed = 7;
        while (!run.Finished) run.Advance(.013);
        loaded.RunToEnd();
        restart.RunToEnd();
        using var done = Episode.Resume(run.Snapshot());
        Check.That(run.NowUs == 2_415_123 && run.Snapshot() == loaded.Snapshot() && run.Snapshot() == restart.Snapshot() &&
            done.Snapshot() == run.Snapshot() && done.Results is [{ Side: "Юг", Achieved: false }] &&
            done.ActorResult("Бета").Objective?.Contest?.Progress.HeldUs == 2_000_000 &&
            done.CaptureHistory("Бета") is [{ TimeUs: 415_123, Stage: CaptureStage.Started },
                { TimeUs: 2_415_123, Stage: CaptureStage.Completed }] &&
            done.CaptureHistory("Альфа").Length == 0 && done.CaptureHistory(null).Length == 0 &&
            done.ResearchPosition().Length == 0 &&
            !Scenario.Write(done.Results).Contains(north.Vehicle),
            "Progress is independent of split advances, speed and restart. A defender sees no enemy id.");

        Episode WithInterrupt(long interval, long duration, bool repeat = false)
        {
            var driver = first.Actors[0] with { Local = true, Program = new("interrupt", "1", External: true) };
            var battle = Start(scenario with { Actors = [driver, scenario.Actors[1]], IntervalUs = interval,
                DurationUs = duration, Contest = new(BattleKind.Position, 1) });
            battle.Bind(driver.Actor, new Interrupt(repeat));
            battle.RunToEnd();
            return battle;
        }
        using var interrupted = WithInterrupt(300_000, 2_000_000);
        using var deadline = WithInterrupt(1_000_000, 1_000_000);
        Check.That(interrupted.NowUs == 1_600_000 && interrupted.Events.Count(e => e.Kind == "position") == 3 &&
            !deadline.Results[0].Achieved && deadline.Events.Count(e => e.Kind == "decision") == 2,
            "A gap shorter than a second resets progress. At the deadline the final complete group counts first.");

        using var repeated = WithInterrupt(100_000, 1_000_000, true);
        using var recent = Episode.Resume(repeated.Snapshot());
        var notices = recent.CaptureHistory("Бета");
        Check.That(notices is [{ TimeUs: 300_000, Stage: CaptureStage.Reset }, ..,
            { TimeUs: 1_000_000, Stage: CaptureStage.Started }] && notices.Length == 8 &&
            notices.SequenceEqual(repeated.CaptureHistory(null)) && !repeated.Results[0].Achieved,
            "The final incomplete hold adds no completion. Keep only the latest eight changes after reload.");

        using var crossing = Start(scenario with
        {
            Actors = [first.Actors[0] with { Local = true, Destination = new(44, 80) }, scenario.Actors[1]],
            Vehicles = [north with { Start = new(new(40, 80), 0) }, first.Vehicles[1]],
            Goals = [attack, defense with { Center = new(40.1, 80), RadiusM = .01 }]
        });
        crossing.RunToEnd();
        var visits = crossing.Events.Where(e => e.Kind == "position").ToArray();
        Check.That(visits is [var enter, var leave] && enter.TimeUs > 1_000_000 && leave.TimeUs < 1_100_000 &&
            leave.TimeUs > enter.TimeUs && crossing.Contest?.HeldUs == 0,
            "One ordinary step contains a complete visit. Both rim crossings must be processed by the shared clock.");

        var pass = new Trajectory(new(0, 0, 0), new(10, 0, 0), default, default, 100_000);
        var turn = pass with { Start = new(1, 0, 0), End = new(-1, 0, 0, Math.PI), GroundArc = (default, default) };
        Check.That(Episode.ZoneChange(pass, new(5, 0), 1) == 40_000 &&
            Episode.ZoneChange(pass, new(0, 0), 5) == 50_001 &&
            Episode.ZoneChange(pass, new(-1, 0), 1) == 1 &&
            Episode.ZoneChange(turn, new(0, 1), .1) is > 46_000 and < 47_000,
            "Detect straight and turning pass-through, including departure one microsecond after the rim.");
    }
}
