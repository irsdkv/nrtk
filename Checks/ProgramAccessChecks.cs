namespace Nrtk;

static class ProgramAccessChecks
{
    private sealed class Agent(string? identity, bool fail = false) : IActorProgram
    {
        public string? FileSha256 => identity;
        public int Calls;
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            Calls++;
            if (fail) throw new IOException("program fault");
            return new(new ProgramReply([], "Готово", call.Memory));
        }
    }

    private static void Deny(Episode battle, string actor, Agent program)
    {
        try
        {
            battle.Bind(actor, program);
            throw new Exception("An unauthorized program binding was accepted.");
        }
        catch (InvalidOperationException) { }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        string catalog = Read("catalog.json");
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var spec = new ProgramSpec("local", "1", true, InitialMemory: "private");
        var own = scenario.Actors[0] with { Program = spec };
        var other = scenario.Actors[1] with { Program = spec, OpponentFileSha256 = new string('A', 64) };
        var setup = scenario with { PlayerSide = own.Side, Actors = [own, other] };
        using var player = Episode.Load(catalog, Scenario.Write(setup));
        string saved = player.Snapshot();
        using var resumed = Episode.Resume(saved);
        using var restart = resumed.Restart();
        foreach (var battle in new[] { player, resumed, restart })
        {
            var candidate = new Agent(new string('B', 64));
            Deny(battle, other.Actor, candidate);
            Deny(battle, other.Actor, new(null));
            var original = new Agent(other.OpponentFileSha256, fail: true);
            var peer = new Agent(null);
            battle.Bind(other.Actor, original);
            battle.Bind(own.Actor, new Agent(null));
            battle.Bind(own.Actor, peer);
            Deny(battle, other.Actor, new(other.OpponentFileSha256));
            battle.Advance(1);
            Check.That(battle.Cycle.TechnicalPause && !battle.CanBind(other.Actor) && !battle.CanBind(own.Actor),
                "Neither the opponent nor a held peer can be replaced during recovery.");
            Deny(battle, own.Actor, candidate);
            Deny(battle, other.Actor, candidate);
            Check.That(battle.Cycle.Retry(other.Actor) && original.Calls == 2 && candidate.Calls == 0 && peer.Calls == 1,
                "Retry must use only the previously bound program without reissuing the peer.");
        }
        using var legacy = Episode.Load(catalog, Scenario.Write(setup with
            { Actors = [own, other with { OpponentFileSha256 = null }] }));
        Check.That(legacy.UnverifiedOpponent && !legacy.CanBind(other.Actor), "Metadata alone cannot identify a saved opponent.");
        Deny(legacy, other.Actor, new(null));

        using var research = Episode.Load(catalog, Scenario.Write(setup with { PlayerSide = null }));
        research.Bind(own.Actor, new Agent(null));
        research.Bind(other.Actor, new Agent(null, fail: true));
        research.Advance(1);
        research.Bind(other.Actor, new Agent(null));
        Check.That(research.Cycle.Retry(other.Actor), "A researcher can still replace the failing actor.");
        research.Advance(0);
        Check.That(research.CanSave && research.Events.Count(e => e.Kind == "decision") == 2,
            "Recovery commits the held peer and the replacement exactly once.");
    }
}
