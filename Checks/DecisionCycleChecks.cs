namespace Nrtk;

static class DecisionCycleChecks
{
    private sealed class Clock : TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }

    // Complete in-line so the injected clock controls the exact receipt time.
    private sealed class Agent : IActorProgram
    {
        public (ProgramCall Call, CancellationToken Stop, TaskCompletionSource<ProgramReply> Result) Current;

        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            TaskCompletionSource<ProgramReply> result = new();
            Current = (call, token, result);
            return new(result.Task);
        }
    }

    private static readonly ActorProfile[] Actors = new[] { "a", "b" }.Select(id =>
        new ActorProfile("side", id, "v" + id, default, true, false, 1, false)
        { Program = new("test", "1", InitialMemory: "initial") }).ToArray();
    private static ActorView Input(string actor) => new(actor, 0, null, null, null, null);
    private static ProgramReply Reply(string state) => new([], "Нет действия", state);

    private static void CheckRetryBeforePoll(DecisionMode mode)
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var spec = new ProgramSpec("local", "1", true, InitialMemory: "initial");
        var actors = scenario.Actors.Select(a => a with { Program = spec }).ToArray();
        string first = actors[0].Actor, second = actors[1].Actor;
        foreach (bool poll in new[] { true, false })
        {
            using var run = Episode.Load(Read("catalog.json"), Scenario.Write(scenario with { Actors = actors, Mode = mode }));
            Agent a = new(), b = new();
            run.Bind(first, a);
            run.Bind(second, b);
            run.Advance(.5);
            a.Current.Result.SetException(new IOException("FirstFailure"));
            run.Advance(.5);
            run.Paused = true;
            b.Current.Result.SetException(new IOException("SecondFailure"));
            Check.That(run.Cycle.TechnicalPause && run.Cycle.Status[1].Error == "SecondFailure",
                "The second failure arrives while the first holds the group.");
            if (poll) run.Advance(0);
            Check.That(run.Cycle.Retry(second) && run.Cycle.Retry(first), "Both actors may retry during the pause.");
            b.Current.Result.SetResult(Reply("second"));
            a.Current.Result.SetResult(Reply("first"));
            run.Paused = false;
            run.Advance(0);

            var failures = run.Events.Where(e => e.Kind == "program-error").ToArray();
            Check.That(failures.Select(e => (e.Source, e.Detail)).SequenceEqual([(first, "FirstFailure"), (second, "SecondFailure")]) &&
                failures.All(e => e.Decision == new DecisionEvidence(1, 1, "initial", null)) &&
                actors.All(a => run.EventsFor(a.Actor).All(e => e.Kind != "program-error")) &&
                run.Events.Count(e => e.Kind == "decision" && e.Decision?.Attempt == 2) == 2 && run.CanSave,
                $"Only the researcher retains both original failures once, regardless of polling ({poll}). Got {string.Join(", ", failures.Select(e => e.Detail))}.");
        }
    }

    public static void Run()
    {
        foreach (var mode in Enum.GetValues<DecisionMode>())
        {
            CheckRetryBeforePoll(mode);
            var clock = new Clock();
            Agent a = new(), b = new();
            IActorProgram Resolve(string actor) => actor == "a" ? a : b;
            List<string> errors = [];
            DecisionCycle group = new(Actors, Resolve, mode, time: clock, failed: (_, e) => errors.Add(e));
            for (int i = 0; i < 2; i++)
            {
                group.Open(i + 1, [Input("b"), Input("a")]);
                var first = i == 0 ? a.Current : b.Current;
                var last = i == 0 ? b.Current : a.Current;
                first.Result.SetResult(Reply(first.Call.Id.Actor));
                clock.Milliseconds += 3000;
                Check.That(group.Collect() == null && group.Memory("a") == (i == 0 ? "initial" : "a"),
                    "A ready program must not commit memory before the world reaches the boundary.");
                group.ReachBoundary();
                clock.Milliseconds += 2000;
                last.Result.SetResult(Reply(last.Call.Id.Actor));
                clock.Milliseconds += 1;
                var pair = group.Collect()!;
                Check.That(pair.Select(r => r.Reply!.Memory).SequenceEqual(["a", "b"]) && group.Collect() == null,
                    "A response at the deadline is timely. Apply once, in scenario order, regardless of arrival order.");
            }

            group.Open(3, [Input("a"), Input("b")]);
            group.ReachBoundary();
            clock.Milliseconds += 1800;
            a.Current.Result.SetResult(Reply("timely"));
            group.Paused = true;
            clock.Milliseconds += 5000;
            Check.That(group.Collect() == null && group.Waited.TotalMilliseconds == 1800, "Pause freezes the shared limit.");
            group.Paused = false;
            clock.Milliseconds += 201;
            if (mode == DecisionMode.Comparison)
                Check.That(group.Collect() == null && group.TechnicalPause && group.Memory("a") == "a",
                    "Comparison holds the complete group even after timeout.");
            b.Current.Result.SetResult(Reply("late"));
            var results = group.Collect()!;
            bool skip = mode == DecisionMode.Interactive;
            Check.That(results[0].Reply?.Actions.Length == 0 && (results[1].Reply == null) == skip &&
                group.Memory("a") == "timely" && group.Memory("b") == (skip ? "b" : "late"),
                "Late polling cannot turn a skip into an empty action or let an earlier answer reset the limit.");

            var checkpoint = group.Capture();
            var session = a.Current.Call.Id.Session;
            group = new(Actors, Resolve, mode, checkpoint, clock, (_, e) => errors.Add(e));
            group.Open(4, [Input("a"), Input("b")]);
            var held = a.Current;
            var failed = b.Current;
            Check.That(held.Call.Id.Session != session && held.Call.Memory == "timely",
                "Resume issues fresh IDs with committed memory.");
            failed.Result.SetException(new IOException("diagnosis"));
            held.Result.SetResult(Reply("held"));
            clock.Milliseconds += 5000;
            Check.That(!group.TechnicalPause && group.Status[1].Error == "diagnosis", "Failure must not stop world events early.");
            group.ReachBoundary();
            Check.That(group.Collect() == null && group.TechnicalPause && group.Memory("a") == "timely" &&
                !group.Retry("a") && group.Retry("b"), "Hold a ready peer without reissuing it on failure.");
            group.Paused = true;
            var replaced = b.Current;
            Check.That(group.Retry("b") && replaced.Stop.IsCancellationRequested, "Retry replaces only the missing attempt.");
            var retry = b.Current;
            replaced.Result.SetResult(Reply("stale"));
            Check.That(group.Collect() == null && group.TechnicalPause && retry.Call == failed.Call with
                { Id = failed.Call.Id with { Attempt = 3 } }, "Retry preserves input and memory; old output cannot satisfy it.");
            retry.Result.SetResult(Reply("recovered"));
            Check.That(group.Collect() == null && group.Paused && !group.TechnicalPause && group.Memory("a") == "timely",
                "Technical recovery never resumes the world on behalf of the user.");
            group.Paused = false;
            Check.That(group.Collect()!.Length == 2 && errors.SequenceEqual(["diagnosis"]) &&
                group.Memory("a") == "held" && group.Memory("b") == "recovered",
                "Commit exactly one result per actor after explicit resume.");

            group.Open(5, []);
            group.ReachBoundary();
            Check.That(group.Collect()!.Length == 0, "No ready actor means no waiting.");

            group.Open(6, [Input("b")]);
            try { group.Capture(); throw new Exception("An open cycle is not a save point."); }
            catch (InvalidOperationException) { }
            if (skip)
            {
                var timedOut = b.Current;
                group.ReachBoundary();
                clock.Milliseconds += 2000;
                Check.That(group.Collect()!.Single().Reply == null && timedOut.Stop.IsCancellationRequested,
                    "An interactive cycle may skip everyone.");
                group.Open(7, [Input("b")]);
                timedOut.Result.SetResult(Reply("old"));
                Check.That(!group.Status.Single().Ready && group.Memory("b") == "recovered", "No spill into the next cycle.");
            }
            group.Abort();
            Check.That(b.Current.Stop.IsCancellationRequested && !group.Opened, "Early close cancels outstanding calls.");
            try { group.Capture(); throw new Exception("A discarded cycle is not a save point."); }
            catch (InvalidOperationException) { }
            checkpoint[0] = checkpoint[0] with { Memory = null };
            try { _ = new DecisionCycle(Actors, Resolve, mode, checkpoint); throw new Exception("Missing state accepted."); }
            catch (InvalidDataException) { }
        }
    }
}
