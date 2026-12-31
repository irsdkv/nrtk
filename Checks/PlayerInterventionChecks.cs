namespace Nrtk;

static class PlayerInterventionChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var original = Scenario.Read<Scenario>(Read("pass.json"));
        var first = original.Actors[0];
        var second = original.Actors[1];
        var plan = original with
        {
            PlayerSide = first.Side,
            Actors = [first with { Role = ActorRole.Commander }, second with { Role = ActorRole.Commander }]
        };
        using var battle = Episode.Load(Read("catalog.json"), Scenario.Write(plan));
        long directive = battle.View(first.Actor).Brief.DirectiveRevision;
        var persistent = battle.SendPlayerMessage(first.Actor, PlayerMessageKind.Instruction,
            "Не расходуй общий резерв без моего разрешения", PlayerInstructionDuration.UntilCancelled);
        var question = battle.SendPlayerMessage(first.Actor, PlayerMessageKind.Question, "Сколько осталось техники?");
        var report = battle.SendPlayerMessage(first.Actor, PlayerMessageKind.ReportRequest, "Доложи о связи");
        var once = battle.SendPlayerMessage(first.Actor, PlayerMessageKind.Instruction, "Проверьте северную переправу");
        Check.That(battle.PlayerMessageRevision(first.Actor) == 4 &&
            battle.View(first.Actor).Brief.DirectiveRevision == directive &&
            battle.PlayerInstructions(first.Actor).Select(m => m.Number).SequenceEqual([persistent.Number, once.Number]),
            "Questions and report requests must not replace instructions or become operator text programs.");

        battle.AcknowledgePlayerMessages(first.Actor, question.Revision, "Ограничение принято; состояние запасов сообщено");
        Check.That(battle.PlayerMessages(first.Actor).Single(m => m.Number == question.Number).State == PlayerMessageState.Considered &&
            battle.PlayerMessages(first.Actor).Single(m => m.Number == report.Number).State == PlayerMessageState.Pending &&
            battle.PlayerInstructions(first.Actor).Length == 2,
            "A reply acknowledges only the read prefix and leaves a persistent instruction active.");
        battle.CancelPlayerMessage(first.Actor, persistent.Number);
        Check.That(battle.PlayerMessageRevision(first.Actor) == 5 &&
            battle.PlayerInstructions(first.Actor).Select(m => m.Number).SequenceEqual([once.Number]),
            "Explicit cancellation has a new mandatory revision and removes only its addressed instruction.");
        battle.AcknowledgePlayerMessages(first.Actor, once.Revision, "Разовая проверка поручена; доклад связи получен");
        int events = battle.Events.Count;
        battle.AcknowledgePlayerMessages(first.Actor, once.Revision, "Повтор ответа");
        Check.That(battle.PlayerInstructions(first.Actor).Length == 0 && battle.Events.Count == events,
            "A consumed once-only instruction must not govern later turns, and repeated acknowledgment has no duplicate effect.");

        long revision = battle.PlayerMessageRevision(first.Actor);
        Reject(() => battle.SendPlayerMessage(second.Actor, PlayerMessageKind.Instruction, "Действуй"));
        Reject(() => battle.SendPlayerMessage(first.Actor, PlayerMessageKind.Question, "Запасы?", PlayerInstructionDuration.UntilCancelled));
        Reject(() => battle.AcknowledgePlayerMessages(first.Actor, revision + 1, "Неизвестная редакция"));
        Check.That(battle.PlayerMessageRevision(first.Actor) == revision && battle.Events.Count == events,
            "Rejected recipient, message type and acknowledgment inputs must not mutate state.");

        string snapshot = battle.Snapshot();
        using var resumed = Episode.Resume(snapshot);
        Check.That(Scenario.Write(resumed.PlayerMessages(first.Actor)) == Scenario.Write(battle.PlayerMessages(first.Actor)) &&
            resumed.PlayerMessageRevision(first.Actor) == revision && resumed.PlayerInstructions(first.Actor).Length == 0 &&
            resumed.Snapshot() == snapshot,
            "Save/restore must retain messages, revisions, cancellation and replies without reapplying instructions.");
        var next = resumed.SendPlayerMessage(first.Actor, PlayerMessageKind.Instruction, "Действуй самостоятельно",
            PlayerInstructionDuration.UntilCancelled);
        Check.That(next.Revision == revision + 1 && next.Author == TextAuthor.Player,
            "Restoration preserves the next edit identity and player source.");

        using var researcher = Episode.Load(Read("catalog.json"), Scenario.Write(plan with { PlayerSide = null }));
        Check.That(researcher.SendPlayerMessage(second.Actor, PlayerMessageKind.Question, "Доложите вводные").Author == TextAuthor.Researcher,
            "Researcher intervention must remain explicitly distinguishable from player authority.");

        var external = new ProgramSpec("player-ack-check", "1", External: true);
        using var committed = Episode.Load(Read("catalog.json"), Scenario.Write(plan with
        {
            Actors = [plan.Actors[0] with { Program = external }, plan.Actors[1]]
        }));
        var pending = committed.SendPlayerMessage(first.Actor, PlayerMessageKind.Question, "Состояние?");
        committed.Bind(first.Actor, new Answer(pending.Revision));
        committed.Advance(1);
        Check.That(committed.PlayerMessages(first.Actor).Single().State == PlayerMessageState.Considered &&
            committed.EventsFor(first.Actor).Any(e => e.Kind == "player-response"),
            "A player receipt must be produced by a committed ActorAction through the real decision dispatch path.");
    }

    private static void Reject(Action operation)
    {
        try { operation(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return; }
        throw new InvalidOperationException("The invalid player intervention should be rejected.");
    }

    private sealed class Answer(long revision) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) =>
            ValueTask.FromResult(new ProgramReply([new() { PlayerAcknowledgment = new(revision, "Состояние сообщено") }],
                "Ответ игроку"));
    }
}
