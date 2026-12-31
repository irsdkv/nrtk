namespace Nrtk;

public enum PlayerMessageKind { Question, ReportRequest, Instruction }
public enum PlayerInstructionDuration { Once, UntilCancelled }
public enum PlayerMessageState { Pending, Considered, Blocked, Cancelled }

public sealed record PlayerMessage(long Number, string Actor, PlayerMessageKind Kind, string Text,
    PlayerInstructionDuration Duration, TextAuthor Author, long Revision, long SubmittedUs,
    PlayerMessageState State = PlayerMessageState.Pending, long? AnsweredUs = null, string? Response = null);

public sealed record PlayerMessageAcknowledgment(long ThroughRevision, string Response, bool Blocked = false);

public sealed partial record ActorAction
{
    public PlayerMessageAcknowledgment? PlayerAcknowledgment { get; init; }
}

public sealed partial class Episode
{
    private readonly Dictionary<string, List<PlayerMessage>> playerMessages = [];

    private sealed partial record SavedBattle
    {
        public PlayerMessage[] PlayerMessages { get; init; } = [];
    }

    public PlayerMessage[] PlayerMessages(string actor)
    {
        Actor(actor);
        return [.. playerMessages.GetValueOrDefault(actor) ?? []];
    }

    public long PlayerMessageRevision(string actor) => PlayerMessages(actor).Select(m => m.Revision).DefaultIfEmpty().Max();

    public PlayerMessage[] PlayerInstructions(string actor) => [.. PlayerMessages(actor).Where(m =>
        m.Kind == PlayerMessageKind.Instruction && m.State != PlayerMessageState.Cancelled &&
        (m.Duration == PlayerInstructionDuration.UntilCancelled || m.State == PlayerMessageState.Pending))];

    public PlayerMessage SendPlayerMessage(string actor, PlayerMessageKind kind, string text,
        PlayerInstructionDuration duration = PlayerInstructionDuration.Once)
    {
        var author = Editor(actor);
        if (Actor(actor).Role != ActorRole.Commander || !Enum.IsDefined(kind) || !Enum.IsDefined(duration) ||
            string.IsNullOrWhiteSpace(text) || kind != PlayerMessageKind.Instruction && duration != PlayerInstructionDuration.Once)
            throw new ArgumentException("Выберите командира стороны, тип обращения и непустой текст. Срок действует только для указания.");
        long revision = checked(PlayerMessageRevision(actor) + 1);
        var message = new PlayerMessage(revision, actor, kind, text.Trim(), duration, author, revision, NowUs);
        if (!playerMessages.TryGetValue(actor, out var messages)) playerMessages.Add(actor, messages = []);
        messages.Add(message);
        LogEdit(actor, author, $"{PlayerMessageLabel(kind)} №{message.Number} · " +
            (kind == PlayerMessageKind.Instruction ? duration == PlayerInstructionDuration.Once ? "Разовое · " : "До отмены · " : "") + message.Text);
        return message;
    }

    public PlayerMessage CancelPlayerMessage(string actor, long number)
    {
        var author = Editor(actor);
        var messages = playerMessages.GetValueOrDefault(actor);
        int index = messages?.FindIndex(m => m.Number == number) ?? -1;
        if (index < 0 || messages![index].Kind != PlayerMessageKind.Instruction)
            throw new ArgumentException("Выберите существующее указание этому командиру.");
        var previous = messages[index];
        if (previous.State == PlayerMessageState.Cancelled) return previous;
        var cancelled = previous with
        {
            Revision = checked(PlayerMessageRevision(actor) + 1), State = PlayerMessageState.Cancelled,
            AnsweredUs = NowUs, Response = "Отменено автором"
        };
        messages[index] = cancelled;
        LogEdit(actor, author, $"Указание №{number} отменено · редакция {cancelled.Revision}");
        return cancelled;
    }

    // Called only when the actor's reply commits. Newer messages remain pending.
    public void AcknowledgePlayerMessages(string actor, long throughRevision, string response, bool blocked = false)
    {
        Actor(actor);
        if (throughRevision < 0 || throughRevision > PlayerMessageRevision(actor) || string.IsNullOrWhiteSpace(response))
            throw new ArgumentException("Проверьте редакцию обращения и текст ответа командира.");
        var pending = playerMessages.GetValueOrDefault(actor)?.Where(m =>
            m.Revision <= throughRevision && m.State == PlayerMessageState.Pending).ToArray() ?? [];
        if (pending.Length == 0) return;
        foreach (var message in pending)
        {
            var messages = playerMessages[actor];
            int index = messages.FindIndex(m => m.Number == message.Number);
            messages[index] = message with
            {
                State = blocked ? PlayerMessageState.Blocked : PlayerMessageState.Considered,
                AnsweredUs = NowUs, Response = response.Trim()
            };
            journal.Add(NowUs, "player-response", actor,
                $"{PlayerMessageLabel(message.Kind)} №{message.Number} · " +
                (blocked ? "Сообщено о препятствии · " : "Учтено командиром · ") + response.Trim(), audience: actor);
        }
    }

    public static string PlayerMessageLabel(PlayerMessageKind kind) => kind switch
    {
        PlayerMessageKind.Question => "Вопрос",
        PlayerMessageKind.ReportRequest => "Запрос доклада",
        PlayerMessageKind.Instruction => "Указание",
        _ => throw new ArgumentException("Неизвестный тип обращения.")
    };

    private PlayerMessage[] CapturePlayerMessages() => [.. playerMessages.Values.SelectMany(m => m)
        .OrderBy(m => m.Actor, StringComparer.Ordinal).ThenBy(m => m.Number)];

    private void RestorePlayerMessages(PlayerMessage[] saved)
    {
        if (saved == null || saved.Any(m => m == null || !actors.TryGetValue(m.Actor, out var profile) ||
                profile.Role != ActorRole.Commander || m.Number < 1 || m.Revision < m.Number ||
                !Enum.IsDefined(m.Kind) || !Enum.IsDefined(m.Duration) || !Enum.IsDefined(m.Author) ||
                m.Author == TextAuthor.Scenario || !Enum.IsDefined(m.State) || string.IsNullOrWhiteSpace(m.Text) ||
                m.SubmittedUs < 0 || m.SubmittedUs > NowUs || m.AnsweredUs is { } answer && (answer < m.SubmittedUs || answer > NowUs) ||
                m.Kind != PlayerMessageKind.Instruction && m.Duration != PlayerInstructionDuration.Once ||
                m.State == PlayerMessageState.Pending && (m.AnsweredUs != null || m.Response != null) ||
                m.State != PlayerMessageState.Pending && (m.AnsweredUs == null || string.IsNullOrWhiteSpace(m.Response))) ||
            saved.DistinctBy(m => (m.Actor, m.Number)).Count() != saved.Length ||
            saved.DistinctBy(m => (m.Actor, m.Revision)).Count() != saved.Length)
            throw new InvalidDataException("Повреждены обращения игрока к командирам.");
        playerMessages.Clear();
        foreach (var group in saved.GroupBy(m => m.Actor)) playerMessages.Add(group.Key, [.. group.OrderBy(m => m.Number)]);
    }
}
