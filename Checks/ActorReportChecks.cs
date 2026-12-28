namespace Nrtk;

static class ActorReportChecks
{
    private sealed class Driver : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) => ValueTask.FromResult(
            new ProgramReply([new() { Command = new(FunctionKind.Drive, default)
                { Ground = call.Id.Cycle % 2 == 1 ? GroundOrder.Off : GroundOrder.Stop } }], "Смена режима"));
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        string catalog = Read("catalog.json");
        var first = Scenario.Read<Scenario>(Read("pass.json")) with { PlayerSide = "Север", Mode = DecisionMode.Comparison };
        var north = first.Vehicles[0];
        var goal = first.Goals[0] with { Center = north.Start.Position };
        var setup = first with { DurationUs = 3_500_000, Goals = [goal, first.Goals[1]] };
        string actor = first.Actors[0].Actor;
        Episode Run(Placement vehicle, long? cut)
        {
            var run = Episode.Load(catalog, Scenario.Write(setup with { Vehicles = [vehicle, first.Vehicles[1]] }), cut);
            run.RunToEnd();
            return run;
        }
        static byte[] Export(Episode run)
        {
            using var stream = new MemoryStream();
            run.WriteSummary(stream);
            return stream.ToArray();
        }

        var broken = north with { Conditions = [new("payload", 0)] };
        using var damage = Run(broken, 0);
        using var empty = Run(north with { Charges = 0 }, 0);
        Check.That(damage.Events.First(e => e.Kind == "goal").Detail != empty.Events.First(e => e.Kind == "goal").Detail &&
            damage.ActorResult(actor) is { Outcome.Achieved: false, Changes.Length: 0, Evidence: [{ SampleUs: null }] } &&
            Scenario.Write(damage.ActorResult(actor)) == Scenario.Write(empty.ActorResult(actor)) &&
            damage.EventsFor(actor).SequenceEqual(empty.EventsFor(actor)) && Export(damage).SequenceEqual(Export(empty)),
            "Without return traffic, two different actual failures must produce indistinguishable player evidence.");
        try { damage.ActorResult("Бета"); throw new Exception("The opponent's actor report was exposed."); }
        catch (InvalidOperationException) { }

        using var delivered = Run(broken, null);
        using var loaded = Episode.Resume(delivered.Snapshot());
        using var restart = loaded.Restart();
        try { restart.ActorResult(actor); throw new Exception("An unfinished episode returned a verdict."); }
        catch (InvalidOperationException) { }
        restart.RunToEnd();
        var known = delivered.ActorResult(actor);
        var receipt = known.Evidence.Single();
        Check.That(receipt is { Problem: "Устройство выведено из строя", Available: false, InArea: true } &&
            receipt.SampleUs < receipt.ReceivedUs && receipt.ReceivedUs == delivered.View(actor).SelfReceivedUs &&
            receipt.SampleUs == delivered.View(actor).Self!.SampleUs && known.Changes.Length == 1 &&
            known.Changes[0].ReceivedUs < receipt.ReceivedUs && Scenario.Write(loaded.ActorResult(actor)) == Scenario.Write(known) &&
            Scenario.Write(restart.ActorResult(actor)) == Scenario.Write(known),
            "The latest receipt is newer than an unchanged status. Both clocks and the delivered problem survive reload.");

        var driver = first.Actors[0] with { Local = true, Program = new("driver", "1", true) };
        Episode Drive(long seconds)
        {
            var run = Episode.Load(catalog, Scenario.Write(setup with
            {
                PlayerSide = null, DurationUs = seconds * 1_000_000, Actors = [driver, first.Actors[1]],
                Goals = [goal with { Function = FunctionKind.Drive }, first.Goals[1]]
            }));
            run.Bind(actor, new Driver());
            run.RunToEnd();
            return run;
        }
        using var simultaneous = Drive(1);
        Check.That(simultaneous.Results[0].Reason.Contains("Привод выключен") &&
            simultaneous.ActorResult(actor) is { Outcome: { Achieved: false, Reason: "Причина не установлена" },
                Evidence: [{ SampleUs: 1_000_000, ReceivedUs: 1_000_000, Available: true }] },
            "A same-time reading taken before the final command cannot certify the terminal state.");
        using var changing = Drive(12);
        using var continued = Episode.Resume(changing.Snapshot());
        var history = changing.EventsFor(actor).Where(e => e.Change != null).ToArray();
        Check.That(history.Length > 8 && history.All(e => e.Change!.Vehicle == e.Source &&
                e.Change.ReceivedUs == e.TimeUs && e.Audience == actor) &&
            continued.ActorResult(actor).Changes.SequenceEqual(history.TakeLast(8).Select(e => e.Change!)),
            "Changes are indexed per recipient, in delivery order, with bounded history after restore.");

        var comms = Scenario.Read<Scenario>(Read("communications.json"));
        comms.Actors[0] = comms.Actors[0] with { Role = ActorRole.Commander };
        comms.Goals[0] = comms.Goals[0] with { Vehicles = ["Атлас", "Глаз"] };
        using var group = Episode.Load(catalog, Scenario.Write(comms with { PlayerSide = "Север", DurationUs = 18_000_000 }));
        group.RunToEnd();
        var chief = group.ActorResult(actor);
        var local = group.ActorResult("Кадр");
        var peer = group.View(actor).Peers.Single();
        Check.That(chief.Evidence is [{ Vehicle: "Атлас" }, { Vehicle: "Глаз" }] &&
            chief.Evidence[1].ReceivedUs == peer.ReceivedUs && chief.Evidence[1].SampleUs == peer.State.SampleUs &&
            local.Evidence is [{ Vehicle: "Глаз" }] && local.Changes.All(c => c.Vehicle == "Глаз") &&
            group.ActorResult("Эхо") is { Objective: null, Evidence.Length: 0, Changes.Length: 0 } &&
            Scenario.Write(chief) == Scenario.Write(group.ActorResult(actor)),
            "Switching roles must preserve the commander's private receipt time and each actor's independent objective.");

        var sample = delivered.View(actor).Self! with { Pose = new(new(goal.Center.X + goal.RadiusM, goal.Center.Y), 0), ErrorM = 1 };
        var brief = known.Objective!;
        Check.That(GoalEvidence.Read(brief, sample.Vehicle, sample, receipt.ReceivedUs).InArea == null &&
            GoalEvidence.Read(brief, sample.Vehicle, sample with { NavigationAvailable = false, ErrorM = 0 }, receipt.ReceivedUs).InArea == null,
            "Do not resolve overlapping uncertainty or an old retained position to a current zone.");
    }
}
