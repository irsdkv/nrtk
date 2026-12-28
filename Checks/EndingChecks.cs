namespace Nrtk;

static class EndingChecks
{
    private sealed class Agent : IActorProgram
    {
        public readonly TaskCompletionSource<ProgramReply> Reply = new();
        public ProgramCall Call = null!;
        public CancellationToken Stop;
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            Call = call;
            Stop = token;
            return new(Reply.Task);
        }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = Read("catalog.json");
        CheckRelease(scenario, Scenario.Read<Catalog>(catalog).Builds[0]);
        var north = scenario.Vehicles[0];
        foreach (long until in new long[] { 0, 400_001, 1_000_000, 1_200_000 })
        {
            var s = scenario with
            {
                Goals = [scenario.Goals[0] with { Center = north.Start.Position, Function = FunctionKind.Drive },
                    scenario.Goals[1]],
                EndWhen = scenario.Goals[0].Side,
                Vehicles = [north with { Charges = 1, Conditions = [new("drive", OutageUntilUs: until)] },
                    scenario.Vehicles[1]]
            };
            using var battle = Episode.Load(catalog, Scenario.Write(s));
            battle.RunToEnd();
            Check.That(battle.EndedEarly && battle.NowUs == until && battle.CanSave &&
                battle.Results[0].Achieved && battle.Machines[0].Charges == 1 &&
                battle.Events.Count(e => e.Kind == "decision") == (until > s.IntervalUs ? 2 : 0),
                "Restored drive ends at its actual event. Only earlier complete groups may commit.");
            var discarded = battle.Events.Where(e => e.Kind == "call-discarded").ToArray();
            Check.That(discarded.Length == (until == 0 ? 0 : 2) && discarded.All(e =>
                e.TimeUs == until && e.Input?.NowUs == (until > s.IntervalUs ? s.IntervalUs : 0) &&
                e.Decision is { Attempt: 1, Reply: null } && e.Request == null && e.CommandId == null),
                "An early goal, including at the boundary, records only calls actually opened.");
            if (until == 400_001) CheckDiscard(s, catalog);
            using var restored = Episode.Resume(battle.Snapshot());
            restored.RunToEnd();
            Check.That(restored.Snapshot() == battle.Snapshot(), "A finished checkpoint is read-only.");
        }
    }

    private static void CheckRelease(Scenario s, Build ground)
    {
        var craft = FieldCatalog.Create(FieldCatalog.All.Single(p => p.SourceId == "air-saka" && p.Variant == "Дневной"));
        var carrier = s.Vehicles[0];
        var target = s.Vehicles[1] with { Conditions = [new("camera", OutageUntilUs: 4_000_000)] };
        var pilot = s.Actors[0] with { Actor = "Пилот", Vehicle = "Малый", CanUsePayload = false,
            Feeds = [new("Малый", Live: true)], Flight = new(AirMode.Hover, 1, 1, LaunchAction.Release) };
        var setup = s with
        {
            EndWhen = s.Goals[1].Side,
            Actors = [.. s.Actors.Select(a => a with { Local = true, CanDrive = false, CanUsePayload = false }), pilot],
            Vehicles = [carrier, target, new(pilot.Vehicle, craft.Id, craft.Version, new(new(20, 83), 0))
                { Mount = new(carrier.Vehicle, new(0, 0, 2), 35, 3) }],
            Goals = [s.Goals[0] with { Vehicles = [carrier.Vehicle, pilot.Vehicle] },
                s.Goals[1] with { Center = target.Start.Position, Function = FunctionKind.Camera }]
        };
        // The 3 s order needs 62.5 ms to transmit and 937.5 ms to arrive.
        setup = setup.ExplicitNetwork([ground, craft]);
        setup = setup with { Links = [.. setup.Links.Select(l => l with { LatencyUs = 937_500 })] };
        using var run = Episode.Load(Scenario.Write(new Catalog(2, [ground, craft])), Scenario.Write(setup));
        run.RunToEnd();
        Check.That(run.CanSave && run.EndedEarly && run.NowUs == 4_000_000 &&
            run.Events.Single(e => e.Kind == "release").TimeUs == run.NowUs &&
            run.Events.Single(e => e.Kind == "launch").TimeUs == run.NowUs &&
            run.Events.Count(e => e.Kind == "decision") == 9 &&
            run.Machines[2].Flight is { Active: LaunchAction.None, Carrier: null, Mode: AirMode.Hover },
            "Settle the delivered release before the simultaneous goal without accepting another group.");
        using var restored = Episode.Resume(run.Snapshot());
        Check.That(restored.Snapshot() == run.Snapshot(), "An early verdict must retain the completed release.");
    }

    private static void CheckDiscard(Scenario s, string catalog)
    {
        var actor = s.Actors[0] with { Charter = "Ждать", Program = new("external", "1", true, InitialMemory: "before") };
        var setup = Scenario.Write(s with { Actors = [actor, s.Actors[1]] });
        var reply = new ProgramReply([new() { Command = new(FunctionKind.Drive, actor.Destination) }], "Ход", "after");
        string Run(bool ready)
        {
            using var battle = Episode.Load(catalog, setup);
            var agent = new Agent();
            battle.Bind(actor.Actor, agent);
            battle.Advance(.2);
            battle.SetCharter(actor.Actor, "Действовать");
            if (ready) agent.Reply.SetResult(reply);
            battle.RunToEnd();
            string saved = battle.Snapshot();
            if (!ready) agent.Reply.SetResult(reply);
            using var loaded = Episode.Resume(saved);
            var entry = loaded.Events.Single(e => e.Kind == "call-discarded" && e.Source == actor.Actor);
            Check.That(agent.Stop.IsCancellationRequested && battle.Snapshot() == saved &&
                entry.Input != null && Scenario.Write(entry.Input) == Scenario.Write(agent.Call.Input) &&
                entry.Decision == new DecisionEvidence(1, 1, "before", null) &&
                loaded.View(actor.Actor).Brief.Charter.Text == "Действовать" && loaded.Cycle.Memory(actor.Actor) == "before" &&
                loaded.EventsFor(s.Actors[1].Actor).All(e => e.Source != actor.Actor || e.Decision == null) &&
                !loaded.Events.Any(e => e.Kind == "decision" || e.Request != null),
                "An abandoned attempt keeps its own original input. Neither its response nor its memory can commit.");
            return saved;
        }
        Check.That(Run(true) == Run(false), "Receipt timing must not alter the archive of a discarded group.");
    }
}
