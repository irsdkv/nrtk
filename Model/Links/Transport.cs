namespace Nrtk;

public sealed record TransportResource(string Id, double BytesPerSecond);
public sealed record TransportLink(string Id, string From, string To, string[] Resources,
    double BytesPerSecond, long LatencyUs, double Success = 1, bool Multicast = false, string? Line = null);

internal sealed record Endpoint(string Address, string? Node);
internal readonly record struct LinkCondition(double BytesPerSecond, double Success,
    double SourceBytesPerSecond = double.PositiveInfinity, List<DataPort>? Ports = null);

// Paths contain link IDs. An empty path is a source waiting for its first route.
// Each batch occupies one queue slot (measured in bytes) or one physical transfer.
internal sealed partial class Transport
{
    internal sealed record Copy(Endpoint Target, string[] Path);
    internal sealed record Batch(Message Message, int Attempt, string Node, long QueuedUs,
        int Hop, Copy[] Copies, long RecheckUs = long.MaxValue);
    internal sealed record Active(Batch Batch, double[] Chances, double Rate, long SinceUs, double PriorBytes)
    {
        // Derived from the powered path. Restore it after all transmitters are powered.
        [System.Text.Json.Serialization.JsonIgnore] public HashSet<DataPort> Ports { get; init; } = [];
    }
    internal sealed record Flight(Batch Batch, long DueUs);
    internal sealed record State(long NowUs, double ReleasedBytes, Batch[] Waiting, Active[] Sending, Flight[] Sent);

    private readonly Dictionary<string, TerminalProfile> nodes;
    private readonly Dictionary<string, TransportLink> links;
    private readonly Dictionary<string, double> rates;
    private readonly ILookup<string, TransportLink> outgoing;
    private readonly Func<string, TerminalState> status;
    private readonly Func<TransportLink, LinkCondition> condition;
    private readonly Func<string, bool>? startSender;
    private readonly Action<string>? stopSender;
    private readonly Func<string, bool, bool>? dataPath;
    private readonly Random random;
    private readonly Journal journal;
    private readonly bool commandModel;
    private readonly List<Batch> waiting = [];
    private readonly List<Active> active = [];
    private readonly List<Flight> sent = [];
    private readonly HashSet<string> occupied = [];
    private double releasedBytes;

    public Transport(TerminalProfile[] nodes, TransportLink[] links, TransportResource[] resources,
        Func<string, TerminalState> status, Func<TransportLink, LinkCondition> condition,
        Random random, Journal journal, Func<string, bool>? startSender = null, Action<string>? stopSender = null,
        Func<string, bool, bool>? dataPath = null, bool commandModel = false)
    {
        Validate(nodes, links, resources);
        this.nodes = nodes.ToDictionary(n => n.Id);
        this.links = links.ToDictionary(l => l.Id);
        var bandwidth = resources.ToDictionary(r => r.Id, r => r.BytesPerSecond);
        rates = links.ToDictionary(l => l.Id, l => Math.Min(l.BytesPerSecond, l.Resources.Min(r => bandwidth[r])));
        outgoing = links.OrderBy(l => l.Id, StringComparer.Ordinal).ToLookup(l => l.From);
        this.status = status;
        this.condition = condition;
        this.random = random;
        this.journal = journal;
        this.startSender = startSender;
        this.stopSender = stopSender;
        this.dataPath = dataPath;
        this.commandModel = commandModel;
    }

    public static void Validate(TerminalProfile[] nodes, TransportLink[] links, TransportResource[] resources)
    {
        static bool Invalid(double rate) => !double.IsFinite(rate) || rate <= 0;
        var names = new HashSet<string>();
        var channels = new HashSet<string>();
        var edges = new HashSet<string>();
        if (nodes.Any(n => n == null || string.IsNullOrWhiteSpace(n.Id) || !names.Add(n.Id) || n.QueueBytes <= 0) ||
            resources.Any(r => r == null || string.IsNullOrWhiteSpace(r.Id) || !channels.Add(r.Id) || Invalid(r.BytesPerSecond)) ||
            links.Any(l => l == null || string.IsNullOrWhiteSpace(l.Id) || !edges.Add(l.Id) ||
                !names.Contains(l.From) || !names.Contains(l.To) || l.From == l.To ||
                l.Resources.Length == 0 || l.Resources.Distinct().Count() != l.Resources.Length ||
                !l.Resources.All(channels.Contains) || Invalid(l.BytesPerSecond) || l.LatencyUs < 0 ||
                !double.IsFinite(l.Success) || l.Success is < 0 or > 1))
            throw new InvalidDataException("Проверьте узлы, очереди, соединения, скорость, задержку и вероятность доставки.");
    }

    public long NowUs { get; private set; }
    public bool Sending(string node)
    {
        foreach (var a in active)
            if (a.Batch.Node == node) return true;
        return false;
    }

    public bool Emitting(string node)
    {
        foreach (var a in active)
            if (a.Batch.Node == node && Edge(a.Batch).Line == null) return true;
        return false;
    }

    public bool Receiving(string node)
    {
        foreach (var a in active)
            for (int i = 0; i < a.Batch.Copies.Length; ++i)
                if (a.Chances[i] >= 0 && links[a.Batch.Copies[i].Path[a.Batch.Hop]].To == node) return true;
        return false;
    }
    public double SentBytes => releasedBytes + active.Sum(Progress);

    public (bool Queued, bool Sending) SenderMailState(string sender, long id)
    {
        bool Own(Batch b) => b.Hop == 0 && b.Message.Id == id && b.Message.Sender == sender &&
            (b.Message.Body.Text != null || b.Message.Body.Forwarded != null);
        return (waiting.Any(Own), active.Any(a => Own(a.Batch)));
    }

    private TransportLink Edge(Batch batch) => links[batch.Copies[0].Path[batch.Hop]];
    private long After(long us) => NowUs > long.MaxValue - us ? long.MaxValue : NowUs + us;
    private double Progress(Active a) => Math.Min(a.Batch.Message.Bytes, a.PriorBytes + (NowUs - a.SinceUs) * a.Rate / 1e6);

    // Anchor completion at the last rate change. Additional model steps and saves
    // do not re-round the remaining duration or accumulate integration error.
    private static long Finish(Active a)
    {
        double us = Math.Ceiling((a.Batch.Message.Bytes - a.PriorBytes) * 1e6 / a.Rate);
        return us >= long.MaxValue - a.SinceUs ? long.MaxValue : a.SinceUs + Math.Max(1, (long)us);
    }

    public long NextUs
    {
        get
        {
            long next = long.MaxValue;
            foreach (var b in waiting) next = Math.Min(next, Math.Min(b.Message.DeadlineUs, b.RecheckUs));
            foreach (var a in active) next = Math.Min(next, Math.Min(a.Batch.Message.DeadlineUs, Finish(a)));
            foreach (var f in sent) next = Math.Min(next, Math.Min(f.Batch.Message.DeadlineUs, f.DueUs));
            return next;
        }
    }

    private bool Ready(TransportLink link) =>
        status(link.To) == TerminalState.Ready && condition(link).BytesPerSecond > 0;

    public void CheckCapacity(string from, string? to, int bytes)
    {
        void Check(TerminalProfile node)
        {
            if (node.QueueBytes < bytes)
                throw new InvalidDataException($"Передача из «{from}» требует {bytes} байт. " +
                    $"В очереди «{node.Id}» помещается только {node.QueueBytes} байт.");
        }

        Check(nodes[from]);
        if (to == null || Route(from, to, bytes, configured: true).Length != 0) return;
        // No route at all is valid. Only reject if every declared route is too small.
        foreach (var id in Route(from, to, 1, configured: true))
            Check(nodes[links[id].From]);
    }

    private string[] Route(string from, string? to, int bytes, bool configured = false)
    {
        if (to == null || !configured && status(from) != TerminalState.Ready) return [];
        var reached = new Dictionary<string, TransportLink>();
        // Stay on shortest usable paths. Resolve equal-length alternatives
        // by committed relay traffic, then by the original link order.
        var frontier = new PriorityQueue<string, (int Hops, long Load, int Order)>();
        frontier.Enqueue(from, default);
        while (frontier.TryDequeue(out var node, out var rank))
        {
            foreach (var edge in outgoing[node])
            {
                if (edge.To == from || reached.ContainsKey(edge.To) ||
                    edge.To != to && (!nodes[edge.To].Relay || nodes[edge.To].QueueBytes < bytes) ||
                    !configured && !Ready(edge)) continue;
                reached.Add(edge.To, edge);
                if (edge.To == to)
                {
                    var path = new List<string>();
                    for (var end = to; end != from; end = reached[end].From) path.Add(reached[end].Id);
                    path.Reverse();
                    return [.. path];
                }
                long load = commandModel && !configured ? RelayLoad(edge.To) : 0;
                frontier.Enqueue(edge.To, (rank.Hops + 1, rank.Load + load, reached.Count));
            }
        }
        return [];
    }

    private long RelayLoad(string node)
    {
        bool Incoming(Batch b)
        {
            foreach (var c in b.Copies)
                if (c.Path.Length > b.Hop + 1 && links[c.Path[b.Hop]].To == node) return true;
            return false;
        }
        long bytes = 0;
        foreach (var b in waiting)
            if (b.Node == node || Incoming(b)) bytes += b.Message.Bytes;
        foreach (var a in active)
            if (a.Batch.Node == node || Incoming(a.Batch)) bytes += a.Batch.Message.Bytes;
        foreach (var f in sent)
            if (Incoming(f.Batch)) bytes += f.Batch.Message.Bytes;
        return bytes;
    }

    private bool Compatible(Batch a, Batch b)
    {
        if (a.Node != b.Node || a.Message != b.Message || a.Hop != b.Hop ||
            a.Attempt != b.Attempt || a.RecheckUs != long.MaxValue || b.RecheckUs != long.MaxValue) return false;
        var x = Edge(a);
        var y = Edge(b);
        return x.Multicast && y.Multicast && x.BytesPerSecond == y.BytesPerSecond &&
            (x.Id == y.Id || x.Line == null && y.Line == null &&
            x.Resources.Length == y.Resources.Length && x.Resources.All(y.Resources.Contains));
    }

    private void Group(List<Batch> queue, Batch b)
    {
        int index = queue.FindIndex(other => Compatible(other, b));
        if (index < 0) queue.Add(b);
        else queue[index] = queue[index] with { Copies = [.. queue[index].Copies, .. b.Copies] };
    }

    public int QueuedBytes(string node) => checked((int)(nodes[node].QueueBytes - Available(node)));

    private long Available(string node)
    {
        long free = nodes[node].QueueBytes;
        foreach (var b in waiting)
            if (b.Node == node && b.Message.DeadlineUs > NowUs) free -= b.Message.Bytes;
        return free;
    }

    public string[] TrySend(Message message, int attempt, string origin, Endpoint[] destinations)
    {
        if (destinations.Length == 0 || message.Bytes <= 0 || message.DeadlineUs <= NowUs ||
            status(origin) == TerminalState.Destroyed) return [];
        var batches = new List<Batch>();
        foreach (var target in destinations.OrderBy(d => d.Address, StringComparer.Ordinal))
        {
            var path = Route(origin, target.Node, message.Bytes);
            Group(batches, new(message, attempt, origin, NowUs, 0, [new(target, path)],
                path.Length == 0 ? After(1_000_000) : long.MaxValue));
        }

        // A grouped snapshot replaces its entire previous submission atomically.
        long? slot = message.ReplaceKey == null ? null : Reserve(batches[0], (long)batches.Count * message.Bytes);
        if (message.ReplaceKey != null && slot == null) return [];
        var accepted = new List<string>();
        foreach (var b in batches)
        {
            if ((slot ?? Reserve(b, message.Bytes)) is not long since) continue;
            waiting.Add(b with { QueuedUs = since });
            foreach (var c in b.Copies) accepted.Add(c.Target.Address);
            Log(b, "queued", "в очереди", true);
        }
        return [.. accepted];
    }

    // The slot keeps its turn while its contents, route and deadline change.
    // Neither an active transfer nor an in-flight packet can be displaced.
    private long? Reserve(Batch batch, long bytes)
    {
        var message = batch.Message;
        long free = Available(batch.Node);
        long since = NowUs;
        bool Here(Batch b) => b.Node == batch.Node && b.Message.DeadlineUs > NowUs;
        if (message.ReplaceKey != null && (batch.Hop == 0 || commandModel))
        {
            bool SameStream(Batch b) => Here(b) && (b.Hop == 0) == (batch.Hop == 0) &&
                b.Message.Sender == message.Sender && b.Message.ReplaceKey == message.ReplaceKey &&
                b.Message.Recipients.Length == message.Recipients.Length && b.Message.Recipients.All(message.Recipients.Contains) &&
                (batch.Hop == 0 || b.Copies[0].Target == batch.Copies[0].Target);
            bool found = false;
            foreach (var b in waiting)
            {
                if (!SameStream(b)) continue;
                found = true;
                // Two paths may have different transit times.
                if (commandModel && b.Message.Id >= message.Id)
                {
                    Log(batch, "replaced", "в очереди уже есть более новый снимок");
                    return null;
                }
                if (commandModel) since = Math.Min(since, b.QueuedUs);
                free += b.Message.Bytes;
            }
            if (found && free >= bytes)
                waiting.RemoveAll(b =>
                {
                    if (!SameStream(b)) return false;
                    Log(b, "replaced", "заменён новым снимком");
                    return true;
                });
        }
        else if (commandModel && free < bytes)
        {
            // Only replaceable traffic can yield buffer space to a discrete
            // message. Do not evict anything if the message still cannot fit.
            var victims = new List<Batch>();
            foreach (var b in waiting.OrderByDescending(b => b.QueuedUs))
            {
                if (!Here(b) || b.Message.ReplaceKey == null) continue;
                victims.Add(b);
                free += b.Message.Bytes;
                if (free >= bytes) break;
            }
            if (free >= bytes)
                foreach (var b in victims)
                {
                    waiting.Remove(b);
                    Log(b, "replaced", "снимок вытеснен разовым сообщением", true);
                }
        }
        if (free >= bytes) return since;
        Log(batch, "overflow", batch.Hop == 0 ? "очередь заполнена" : "очередь ретранслятора заполнена", true);
        return null;
    }

    public void CancelWaiting(long messageId, string address)
    {
        for (int i = waiting.Count - 1; i >= 0; --i)
        {
            var b = waiting[i];
            if (b.Hop != 0 || b.Message.Id != messageId) continue;
            var kept = b.Copies.Where(c => c.Target.Address != address).ToArray();
            if (kept.Length == 0) waiting.RemoveAt(i);
            else waiting[i] = b with { Copies = kept };
        }
    }

    private void Log(Batch b, string kind, string text, bool local = false)
    {
        var m = b.Message;
        string source = b.Hop == 0 ? m.Sender : b.Node;
        bool visible = local && b.Hop == 0 && m.Body.Ack == null;
        string targets = visible ? "" : " → " + string.Join(", ", b.Copies.Select(c => c.Target.Address));
        if (!visible && kind == "expired")
        {
            string? feed = m.Body switch
            {
                { Live: { } live } => $"Поток наблюдений · замер №{live.Sequence}",
                { Reading: { } reading } => $"Телеметрия · замер №{reading.Self.Sequence}",
                _ => null
            };
            if (feed != null)
            {
                string sender = b.Hop == 0 ? "" : $" · {m.Sender}";
                journal.Add(NowUs, kind, source,
                    $"{feed}{sender}{targets} · {text} · пакет №{Message.Number(m.Id)} · попытка {b.Attempt}");
                journal.Index.RecordFeedExpiry(journal.Entries[^1], m.Sender);
                return;
            }
        }
        journal.Add(NowUs, kind, source, $"№{Message.Number(m.Id)} · попытка {b.Attempt}{targets}. {text}",
            m.Body.Command?.Id, visible ? m.Sender : null);
    }
}
