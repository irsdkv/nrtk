namespace Nrtk;

static class ProgramStopChecks
{
    private sealed class Agent(bool fail) : IActorProgram
    {
        public readonly TaskCompletionSource<ProgramReply> Retry = new();
        public CancellationToken Stop;
        public int Calls;

        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            Calls++;
            Stop = token;
            if (call.Id.Attempt > 1) return new(Retry.Task);
            if (fail) throw new InvalidDataException("Ошибка программы");
            return new(new ProgramReply([new() { Command = new(FunctionKind.Drive, new(55, 55)) }], "Ход", "next"));
        }
    }

    private static void Deny(Action action)
    {
        try
        {
            action();
            throw new Exception("A stopped run must not admit changes or replace the good save.");
        }
        catch (InvalidOperationException) { }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var spec = new ProgramSpec("local", "1", true, InitialMemory: "old");
        scenario = scenario with { Actors = scenario.Actors.Select(a => a with { Program = spec }).ToArray() };
        string actor = scenario.Actors[0].Actor, peer = scenario.Actors[1].Actor;
        using var run = Episode.Load(Read("catalog.json"), Scenario.Write(scenario), cutReturnUs: 100_000);
        var held = new Agent(false);
        var failed = new Agent(true);
        run.Bind(actor, held);
        run.Bind(peer, failed);
        string root = Directory.CreateTempSubdirectory().FullName;
        string path = Path.Combine(root, "good.nrtk");
        try
        {
            run.Save(path);
            var good = File.ReadAllBytes(path);
            run.Advance(.2);
            Check.That(run.Events.Any(e => e.Kind == "cut") && !run.StopForProgramFailure(),
                "Neither an in-world line break nor a program fault before the boundary permits technical closure.");
            run.Advance(.8, stopForSave: true);
            run.Paused = true;
            Check.That(!run.CanSave && run.Cycle.TechnicalPause && run.Cycle.Retry(peer),
                "A pending save cannot bypass a failed group.");
            Check.That(run.StopForProgramFailure() && failed.Stop.IsCancellationRequested &&
                held.Stop.IsCancellationRequested && run.TechnicallyStopped && !run.Finished && !run.CanSave &&
                !run.StopForProgramFailure() && !run.Cycle.Retry(peer) && !run.Cycle.Waiting,
                "Technical closure is final, cancels pending work and awards no outcome.");
            failed.Retry.SetResult(new([], "Поздно", "late"));
            run.Paused = false;
            run.Advance(9, stopForSave: true);
            run.RunToEnd();
            Deny(() => run.SetCharter(actor, "Новый устав"));
            Deny(() => run.Bind(actor, held));
            Deny(() => run.Save(path));
            Check.That(run.NowUs == scenario.IntervalUs && held.Calls == 1 && failed.Calls == 2 &&
                run.Cycle.Memory(actor) == "old" && run.Cycle.Memory(peer) == "old" &&
                run.Events.Last().Kind == "technical-end" && !run.Events.Any(e => e.Kind == "decision" || e.Request != null) &&
                File.ReadAllBytes(path).SequenceEqual(good),
                "Late responses cannot change state, apply held actions or overwrite the last save.");
            using var missing = Episode.LoadSave(path);
            Check.That(missing.NeedsProgram && missing.StopForProgramFailure() && !missing.CanSave,
                "A required program that cannot be reconnected also has a technical exit.");
            using var restored = Episode.LoadSave(path);
            var recovered = new Agent(true);
            restored.Bind(actor, new Agent(false));
            restored.Bind(peer, recovered);
            restored.Advance(1);
            restored.Paused = true;
            Check.That(restored.Cycle.Retry(peer), "The previous good save is playable on its own.");
            recovered.Retry.SetResult(new([], "Готово", "done"));
            Check.That(!restored.StopForProgramFailure(), "A stale confirmation cannot discard a now-complete group.");
            restored.Advance(0);
            Check.That(restored.Paused && !restored.CanSave && restored.Cycle.Memory(actor) == "old",
                "Recovery keeps the user's pause.");
            restored.Paused = false;
            restored.Advance(0, stopForSave: true);
            Check.That(restored.CanSave && restored.NowUs == scenario.IntervalUs &&
                restored.Events.Count(e => e.Kind == "decision") == 2 && restored.Cycle.Memory(peer) == "done",
                "Explicit resume commits each response once.");
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
