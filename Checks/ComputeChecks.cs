namespace Nrtk;

static class ComputeChecks
{
    private sealed class Agent : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            ActorAction[] actions = (call.Id.Actor, call.Memory) switch
            {
                ("А", "") => [new() { Handover = new("Атлас", FunctionKind.Drive, 1, "Б") },
                    new() { Send = new("Нет адреса", "Проверка отказа") }],
                ("Б", "") => [new() { Command = new(FunctionKind.Drive, new(61, 78)) }],
                _ => []
            };
            return new(new ProgramReply(actions, "Проверка очереди", call.Memory + "+"));
        }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var basis = Scenario.Read<Scenario>(Read("pass.json"));
        var board = basis.Actors[0] with { Actor = "А", Local = true, CanUsePayload = false,
            Program = new("count", "1", true, InitialMemory: "") };
        var peer = board with { Actor = "Б", CanDrive = false };
        var scenario = basis with
        {
            DurationUs = 8_000_000,
            Actors = [board, peer, peer with { Actor = "В", Program = peer.Program with { MaxInputBytes = 1_000_000 } },
                peer with { Actor = "Д", Local = false, Human = true }, peer with { Actor = "Е", Human = true },
                basis.Actors[1] with { Local = true, Program = board.Program }],
            People = [new("Е", board.Side, true, false, .6, 0, board.Vehicle)],
            Permissions = [new(new("А", PermissionKind.ManageFunction, board.Vehicle, FunctionKind.Drive)),
                new(new("Б", PermissionKind.Candidate, board.Vehicle, FunctionKind.Drive))]
        };
        var build = Scenario.Read<Catalog>(Read("catalog.json")).Builds[0];
        var design = AssemblyDesign.Standard();
        design = design with
        {
            Parts = [.. design.Parts.Select(p => p.Id == "controller" ?
                p with { Profile = p.Profile with { Power = new(DemandWatts: 10) } } : p)],
            Connections = [.. design.Connections.Select(c =>
                c.Service == Service.Power && c.To == "controller" ? c with { From = "generator" } : c)]
        };
        Episode Start(int slots, string? saved = null)
        {
            var version = build with { Design = design, ComputeSlots = slots };
            var e = saved == null ? Episode.Load(Scenario.Write(new Catalog(2, [version])), Scenario.Write(scenario))
                : Episode.Resume(saved);
            foreach (var a in scenario.Actors) e.Bind(a.Actor, new Agent());
            return e;
        }

        using var run = Start(1);
        run.Advance(1);
        Check.That(run.Cycle.Memory("А") == "+" && run.Cycle.Memory("Б") == "" &&
            run.AssignmentsFor(board.Vehicle).Drive.Actor == "Б" &&
            run.EventsFor("Б").Single(e => e.Kind == "compute-wait") is { Input: null, Decision: null },
            "A withheld actor can receive authority but has no issued input, result or memory update.");
        run.SetExternalPower(board.Vehicle, false);
        run.Advance(2);
        Check.That(run.Inspect(board.Vehicle).Unavailable[FunctionKind.Controller] != null &&
            run.Events.Count(e => e.Kind == "compute-wait") == 2,
            "Unpowered intervals do not consume slots or queue new contention feedback.");
        using var copy = Start(1, run.Snapshot());
        foreach (var battle in new[] { run, copy })
        {
            battle.SetExternalPower(board.Vehicle, true);
            battle.RunToEnd();
        }
        static Entry[] Calls(Episode e) => [.. e.Events.Where(row =>
            row.Kind == "decision" && row.Source is "А" or "Б" or "В")];
        var calls = Calls(run);
        Check.That(calls.Select(e => e.Source).SequenceEqual(["А", "Б", "В", "А", "Б", "В"]) &&
            calls[1].Input is { NowUs: 3_000_000 } view && view.Feedback.Count(f => f.Kind == "compute-wait") == 1 &&
            calls[1].Request?.Assignment == 2 && run.Events.Any(e => e.Kind == "accepted") &&
            calls[3].Input!.Feedback.Count(f => f.Kind == "action-refused") == 1 &&
            run.Cycle.Memory("Е") == "+++" && run.Cycle.Memory("Д") == "++++++++" && run.Cycle.Memory(basis.Actors[1].Actor) == "++++++++" &&
            run.Snapshot() == copy.Snapshot(),
            "Power loss and restore preserve the next turn, fresh assignment, unread feedback and independent actors.");
        // 10 W controller and 5 W idle, six powered seconds at 100 J/ml.
        Check.That(run.Inspect(board.Vehicle).Sources.Single(s => s.Id == "generator").FuelMl == 19.1m,
            "Shared controller demand is paid once, including during competing calls.");
        using var wider = Start(2);
        wider.Advance(3);
        Check.That(Calls(wider).Select(e => e.Source).SequenceEqual(["А", "Б", "А", "В", "Б", "В"]),
            "Even empty replies spend a slot. Rotating grants preserve scenario order within each group.");
    }
}
