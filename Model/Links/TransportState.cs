namespace Nrtk;

internal sealed partial class Transport
{
    private static Active Freeze(Active a) => a with { Chances = [.. a.Chances], Ports = [] };

    // ReleasedBytes excludes active spans. Their progress is reconstructed
    // directly from the same anchors used by the uninterrupted run.
    public State Capture() => new(NowUs, releasedBytes, [.. waiting], [.. active.Select(Freeze)], [.. sent]);

    private bool Valid(Batch b)
    {
        var m = b.Message;
        // A rolling sample can inherit an older slot, never an earlier transmission.
        if (m.Id <= 0 || m.Bytes <= 0 || m.CreatedUs < 0 || m.CreatedUs > NowUs || b.QueuedUs < 0 ||
            m.CreatedUs > b.QueuedUs && (!commandModel || m.ReplaceKey == null) ||
            b.QueuedUs > NowUs || m.DeadlineUs <= NowUs || b.Attempt <= 0 || b.Copies.Length == 0 ||
            !nodes.TryGetValue(b.Node, out var node) || m.Bytes > node.QueueBytes ||
            b.Copies.DistinctBy(c => c.Target.Address).Count() != b.Copies.Length) return false;

        foreach (var c in b.Copies)
        {
            if (!m.Recipients.Contains(c.Target.Address) ||
                c.Target.Node != null && !nodes.ContainsKey(c.Target.Node)) return false;
            if (c.Path.Length == 0)
                return b.Hop == 0 && b.Copies.Length == 1 && b.RecheckUs > NowUs && b.RecheckUs != long.MaxValue;
            if (c.Target.Node == null || b.RecheckUs != long.MaxValue || b.Hop < 0 || b.Hop >= c.Path.Length)
                return false;
            var visited = new HashSet<string>();
            string? last = null;
            foreach (var id in c.Path)
            {
                if (!links.TryGetValue(id, out var link) || !visited.Add(link.From) ||
                    last != null && (link.From != last || !nodes[last].Relay || nodes[last].QueueBytes < m.Bytes))
                    return false;
                last = link.To;
            }
            if (last != c.Target.Node || visited.Contains(last) || links[c.Path[b.Hop]].From != b.Node ||
                b.Copies.Length > 1 && !Compatible(b, b with { Copies = [c] })) return false;
        }
        return true;
    }

    public void Restore(State state)
    {
        static InvalidDataException Invalid() => new("Повреждены маршрут, очередь или прогресс передачи.");
        NowUs = state.NowUs;
        releasedBytes = state.ReleasedBytes;
        if (NowUs < 0 || !double.IsFinite(releasedBytes) || releasedBytes < 0 ||
            state.Waiting.Any(b => !Valid(b)) ||
            state.Sent.Any(f => f.DueUs <= NowUs || !Valid(f.Batch) || f.Batch.Copies.Length != 1 ||
                f.Batch.RecheckUs != long.MaxValue || f.DueUs - NowUs > Edge(f.Batch).LatencyUs))
            throw Invalid();

        foreach (var a in active) stopSender?.Invoke(a.Batch.Node);
        occupied.Clear();
        active.Clear();
        sent.Clear();
        waiting.Clear();
        sent.AddRange(state.Sent);
        waiting.AddRange(state.Waiting);
        foreach (var n in nodes.Keys)
            if (Available(n) < 0) throw Invalid();
        foreach (var a in state.Sending)
        {
            var b = a.Batch;
            if (!Valid(b) || b.RecheckUs != long.MaxValue || a.Chances.Length != b.Copies.Length ||
                a.Chances.Any(p => !double.IsFinite(p) || p != -1 && p is < 0 or > 1) || a.Chances.All(p => p < 0) ||
                !double.IsFinite(a.Rate) || a.Rate <= 0 || a.Rate > rates[Edge(b).Id] ||
                a.SinceUs < Math.Max(b.QueuedUs, b.Message.CreatedUs) || a.SinceUs > NowUs || !double.IsFinite(a.PriorBytes) ||
                a.PriorBytes < 0 || a.PriorBytes >= b.Message.Bytes || Finish(a) <= NowUs ||
                occupied.Overlaps(Edge(b).Resources) || startSender?.Invoke(b.Node) == false)
                throw Invalid();
            occupied.UnionWith(Edge(b).Resources);
            active.Add(Freeze(a));
        }
        for (int i = 0; i < active.Count; ++i)
            if (Refresh(active[i], i) != active[i].Rate ||
                !active[i].Chances.SequenceEqual(state.Sending[i].Chances)) throw Invalid();
    }
}
