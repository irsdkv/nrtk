using System.Collections.Immutable;

namespace Nrtk;

internal sealed class Board
{
    private readonly Journal journal;
    private readonly Delivery delivery;
    private readonly Func<string, ImmutableArray<Permission>>? known;
    private readonly MailProfile mail;
    private readonly BoardSubscription[] subscriptions;
    private readonly Dictionary<string, string> addresses;
    private readonly Dictionary<string, Reader> readers = [];
    private readonly Dictionary<(string Address, string Scope, string Id), BoardRevision> current = [];

    private sealed class Reader(string address)
    {
        public string Address => address;
        public readonly Dictionary<string, BoardGrant> Grants = [];
        public readonly Dictionary<(string Scope, string Id), ReceivedMark> Copies = [];
        public readonly Dictionary<(string Scope, string Id), BoardReply> Replies = [];
        // Keep the immutable decision inputs until a delivery changes them.
        public ImmutableArray<ReceivedMark> Visible;
        public ImmutableArray<BoardReply> Results;
        private ImmutableArray<Permission> prior;
        public ImmutableArray<Permission> Permissions;

        // A managed right is known at the sender only through its last notice.
        // Include other permitted sections even before the first publication.
        public ImmutableArray<Permission> Project(ImmutableArray<Permission> known)
        {
            if (!Permissions.IsDefault && prior == known) return Permissions;
            prior = known;
            var result = known.ToBuilder();
            foreach (var grant in Grants.Values)
            {
                void Add(PermissionKind kind, bool allowed)
                {
                    var key = new PermissionKey(grant.Actor, kind, Address, Scope: grant.Scope);
                    if (allowed && !known.Any(p => p.Key == key)) result.Add(new(key));
                }
                Add(PermissionKind.BoardRead, grant.Read);
                Add(PermissionKind.BoardPublish, grant.Publish);
                Add(PermissionKind.BoardEdit, grant.Edit);
            }
            return Permissions = result.ToImmutable();
        }
    }

    public static void Validate(Scenario scenario)
    {
        HashSet<string> sides = [], addresses = [];
        foreach (var board in scenario.Boards)
        {
            if (board == null || !sides.Add(board.Side) || !scenario.Actors.Any(a => a.Side == board.Side) ||
                string.IsNullOrWhiteSpace(board.Address) || !addresses.Add(board.Address))
                throw new InvalidDataException("Проверьте сторону и уникальный адрес сервиса публикаций.");

            HashSet<(string, string)> grants = [], subscriptions = [];
            foreach (var grant in board.Grants)
                if (grant == null || string.IsNullOrWhiteSpace(grant.Scope) ||
                    !scenario.Actors.Any(a => a.Side == board.Side && a.Actor == grant.Actor) ||
                    !grants.Add((grant.Actor, grant.Scope)))
                    throw new InvalidDataException("Проверьте участника и раздел публикаций в правах доступа.");
            foreach (var sub in board.Subscriptions)
                if (sub == null || sub.IntervalUs <= 0 || sub.IntervalUs > long.MaxValue - scenario.DurationUs ||
                    !grants.Contains((sub.Actor, sub.Scope)) || !subscriptions.Add((sub.Actor, sub.Scope)))
                    throw new InvalidDataException("Проверьте раздел, участника и период подписки.");
        }
    }

    public Board(Scenario scenario, Journal journal, Delivery delivery,
        Func<string, ImmutableArray<Permission>>? known = null)
    {
        this.known = known;
        this.journal = journal;
        this.delivery = delivery;
        mail = scenario.Mail;
        addresses = scenario.Boards.ToDictionary(b => b.Side, b => b.Address);
        foreach (var board in scenario.Boards)
            foreach (var grant in board.Grants)
            {
                if (!readers.TryGetValue(grant.Actor, out var reader))
                    readers.Add(grant.Actor, reader = new(board.Address));
                reader.Grants.Add(grant.Scope, grant);
            }
        subscriptions = scenario.Boards.SelectMany(b => b.Subscriptions).ToArray();
        Schedule(0);
    }

    public BoardGrant Grant(string actor, string scope) => readers[actor].Grants[scope];

    public void SetGrant(BoardGrant grant)
    {
        if (!readers.TryGetValue(grant.Actor, out var reader) || !reader.Grants.ContainsKey(grant.Scope))
            throw new InvalidDataException("Участнику не назначен этот раздел публикаций.");
        reader.Grants[grant.Scope] = grant;
        reader.Permissions = default;
    }

    public long NextUs { get; private set; }

    // Periods are anchored at episode start, including across outages and saves.
    private void Schedule(long nowUs)
    {
        NextUs = long.MaxValue;
        foreach (var sub in subscriptions)
            NextUs = Math.Min(NextUs, nowUs - nowUs % sub.IntervalUs + sub.IntervalUs);
    }

    public void RunDue(long nowUs, Func<string, bool>? absent = null)
    {
        if (nowUs < NextUs) return;
        foreach (var sub in subscriptions)
            if (nowUs % sub.IntervalUs == 0 && absent?.Invoke(sub.Actor) != true) Read(sub.Actor, sub.Scope);
        Schedule(nowUs);
    }

    private bool Send(string from, string to, MessageContent body) =>
        delivery.Send(from, to, body, mail.MessageBytes, mail.LifetimeUs, confirm: body.Edit != null) != null;

    private static bool MayWrite(Reader reader, string scope, bool publish) =>
        reader.Grants.TryGetValue(scope, out var grant) && (publish ? grant.Publish : grant.Edit);

    private bool MayRequest(string actor, Reader reader, string scope, PermissionKind kind) =>
        reader.Project(known?.Invoke(actor) ?? []).Any(p => p.Allowed && p.Key.Kind == kind &&
            p.Key.Actor == actor && p.Key.Endpoint == reader.Address && p.Key.Scope == scope);

    public bool Edit(string actor, BoardEdit edit, long nowUs)
    {
        if (!readers.TryGetValue(actor, out var reader) || !MayRequest(actor, reader, edit.Scope,
                edit.ExpectedVersion == 0 ? PermissionKind.BoardPublish : PermissionKind.BoardEdit) ||
            string.IsNullOrWhiteSpace(edit.Id) || edit.ExpectedVersion < 0 ||
            (edit.Delete ? edit.ExpectedVersion == 0 : string.IsNullOrWhiteSpace(edit.Text)) ||
            !double.IsFinite(edit.Position.X) || !double.IsFinite(edit.Position.Y) ||
            !double.IsFinite(edit.ErrorM) || edit.ErrorM < 0 || edit.ObservedUs < 0 || edit.ObservedUs > nowUs)
            return false;
        return Send(actor, reader.Address, new() { Edit = edit });
    }

    public bool Read(string actor, string scope)
    {
        if (!readers.TryGetValue(actor, out var reader) || !MayRequest(actor, reader, scope, PermissionKind.BoardRead))
            return false;
        BoardRead read = new(scope, [.. reader.Copies.Values.Where(c => c.Mark.Scope == scope)
            .Select(c => new BoardVersion(c.Mark.Id, c.Mark.Version))]);
        return Send(actor, reader.Address, new() { Read = read });
    }

    // Delivery recognizes repeats before invoking this function and retains the outcome.
    private DeliveryResult Apply(Message message, Reader writer, BoardEdit edit, long nowUs)
    {
        var key = (writer.Address, edit.Scope, edit.Id);
        bool publish = edit.ExpectedVersion == 0;
        string? error = !MayWrite(writer, edit.Scope, publish) ? "Нет права на запись" :
            (current.GetValueOrDefault(key)?.Version ?? 0) != edit.ExpectedVersion ? "Версия изменилась" : null;
        long applied = error == null ? edit.ExpectedVersion + 1 : 0;
        if (error == null)
            current[key] = new(edit.Scope, edit.Id, applied, message.Sender, edit.Position,
                edit.Text, edit.ObservedUs, edit.ErrorM, edit.Delete, message.CreatedUs);
        journal.Add(nowUs, "board-edit", message.Sender,
            $"{edit.Scope} · {edit.Id} · {error ?? $"версия {applied}"}", message.Id);
        return new() { Reply = new(message.Id, edit.Scope, edit.Id, applied, error, publish) };
    }

    public DeliveryResult? Receive(Message message, string recipient, long nowUs)
    {
        var body = message.Body;
        if (readers.TryGetValue(message.Sender, out var writer) && writer.Address == recipient)
        {
            if (body.Edit is { } edit) return Apply(message, writer, edit, nowUs);
            if (body.Read is { } read && writer.Grants.GetValueOrDefault(read.Scope)?.Read == true)
            {
                var known = read.Known.ToDictionary(k => k.Id, k => k.Version);
                foreach (var (key, mark) in current)
                    if (key.Address == recipient && key.Scope == read.Scope && mark.Version > known.GetValueOrDefault(mark.Id))
                        Send(recipient, message.Sender, new() { Revision = mark });
            }
        }
        else if (readers.TryGetValue(recipient, out var reader) && reader.Address == message.Sender)
        {
            if (body.Revision is { } mark && reader.Grants.GetValueOrDefault(mark.Scope)?.Read == true)
            {
                var key = (mark.Scope, mark.Id);
                if (reader.Copies.GetValueOrDefault(key)?.Mark.Version >= mark.Version) return null;
                reader.Copies[key] = new(mark, nowUs);
                reader.Visible = default;
                journal.Add(nowUs, "board-received", mark.Author,
                    $"{mark.Scope} · {mark.Id} · версия {mark.Version} · {(mark.Deleted ? "удалено" : mark.Text)}",
                    audience: recipient);
            }
            if (body.Reply is { } reply && MayWrite(reader, reply.Scope, reply.Publish) &&
                delivery.AcceptReply(message.Sender, recipient, reply))
            {
                var key = (reply.Scope, reply.Id);
                if (!reader.Replies.TryGetValue(key, out var latest) || latest.OperationId < reply.OperationId)
                {
                    reader.Replies[key] = reply;
                    reader.Results = default;
                }
                journal.Add(nowUs, "board-reply", message.Sender,
                    $"№{Message.Number(reply.OperationId)} · {reply.Scope} · {reply.Id} · {reply.Error ?? $"версия {reply.AppliedVersion}"}",
                    reply.OperationId, recipient);
            }
        }
        return null;
    }

    public void Reply(Message message, DeliveryResult result)
    {
        if (result.Reply is { } reply && readers.TryGetValue(message.Sender, out var reader) &&
            MayWrite(reader, reply.Scope, reply.Publish))
            Send(reader.Address, message.Sender, new() { Reply = reply });
    }

    public ActorView Project(ActorView view)
    {
        if (!readers.TryGetValue(view.Actor, out var reader)) return view;
        if (reader.Visible.IsDefault) reader.Visible = [.. reader.Copies.Values.Where(c => !c.Mark.Deleted)];
        if (reader.Results.IsDefault)
            reader.Results = [.. reader.Replies.Values.Select(r => r with { OperationId = Message.Number(r.OperationId) })];
        return view with { Marks = reader.Visible, BoardReplies = reader.Results, Permissions = reader.Project(view.Permissions) };
    }

    public IEnumerable<BoardRevision> Publications(string side) =>
        current.Where(pair => pair.Key.Address == addresses.GetValueOrDefault(side) && !pair.Value.Deleted)
            .Select(pair => pair.Value);

    internal sealed record ReaderState(string Actor, BoardGrant[] Grants, ReceivedMark[] Copies, BoardReply[] Replies);
    internal sealed record State(BoardRevision[] Current, ReaderState[] Readers);

    public State Capture() => new([.. current.Values], [.. readers.Select(pair => new ReaderState(pair.Key,
        [.. pair.Value.Grants.Values], [.. pair.Value.Copies.Values], [.. pair.Value.Replies.Values]))]);

    public void Restore(State state, long nowUs)
    {
        foreach (var mark in state.Current)
            if (!readers.TryGetValue(mark.Author, out var writer) || !writer.Grants.ContainsKey(mark.Scope) ||
                mark.Version <= 0 || mark.CreatedUs > nowUs || mark.ObservedUs < 0 || mark.ObservedUs > mark.CreatedUs ||
                !current.TryAdd((writer.Address, mark.Scope, mark.Id), mark))
                throw new InvalidDataException("Неверный автор, время или версия публикации.");
        if (!state.Readers.Select(r => r.Actor).SequenceEqual(readers.Keys))
            throw new InvalidDataException("Изменился состав участников сервиса публикаций.");
        foreach (var saved in state.Readers)
        {
            var reader = readers[saved.Actor];
            if (!saved.Grants.Select(g => g.Scope).SequenceEqual(reader.Grants.Keys) ||
                saved.Grants.Any(g => g.Actor != saved.Actor))
                throw new InvalidDataException("Неверный состав прав на публикации.");
            foreach (var grant in saved.Grants) SetGrant(grant);
            foreach (var copy in saved.Copies)
            {
                var mark = copy.Mark;
                if (!reader.Grants.ContainsKey(mark.Scope) || !readers.TryGetValue(mark.Author, out var author) ||
                    author.Address != reader.Address || !author.Grants.ContainsKey(mark.Scope) ||
                    copy.ReceivedUs > nowUs || copy.ReceivedUs < mark.CreatedUs ||
                    !current.TryGetValue((reader.Address, mark.Scope, mark.Id), out var latest) ||
                    mark.Version <= 0 || mark.Version > latest.Version || mark.Version == latest.Version && mark != latest ||
                    !reader.Copies.TryAdd((mark.Scope, mark.Id), copy))
                    throw new InvalidDataException("Неверная версия или время получения отметки.");
            }
            foreach (var reply in saved.Replies)
                if (!reader.Grants.ContainsKey(reply.Scope) || !reader.Replies.TryAdd((reply.Scope, reply.Id), reply))
                    throw new InvalidDataException("Неверный ответ сервиса публикаций.");
        }
        Schedule(nowUs);
    }
}
