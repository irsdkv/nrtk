namespace Nrtk;

internal sealed partial class Transport
{
    public bool CanReach(string from, string to) =>
        nodes.ContainsKey(from) && nodes.ContainsKey(to) && Route(from, to, 1).Length > 0;

    public void RecheckRoutes()
    {
        for (int i = waiting.Count - 1; i >= 0; --i)
        {
            var b = waiting[i];
            if (b.RecheckUs > NowUs) continue;
            var target = b.Copies[0].Target;
            var path = Route(b.Node, target.Node, b.Message.Bytes);
            if (path.Length == 0)
                waiting[i] = b with { RecheckUs = After(1_000_000) };
            else
            {
                waiting.RemoveAt(i);
                Group(waiting, b with { Copies = [new(target, path)], RecheckUs = long.MaxValue });
            }
        }
    }

    private int Compare(Batch x, Batch y)
    {
        if (commandModel && (x.Message.ReplaceKey == null) != (y.Message.ReplaceKey == null))
            return x.Message.ReplaceKey == null ? -1 : 1;
        int order = x.QueuedUs.CompareTo(y.QueuedUs);
        if (order == 0) order = x.Message.Id.CompareTo(y.Message.Id);
        if (order == 0) order = x.Attempt.CompareTo(y.Attempt);
        if (order == 0) order = string.CompareOrdinal(x.Copies[0].Target.Address, y.Copies[0].Target.Address);
        return order;
    }

    // A lost receiver cannot rejoin midway. In multicast its loss does not
    // change the rate of other copies, which share the transmitter's profile.
    private double Refresh(Active a, int preceding)
    {
        // A unicast waits for its whole path. For multicast a busy receiver
        // misses only its own copy, just like a receiver that cannot keep up.
        bool Busy(List<DataPort>? ports)
        {
            if (ports == null) return false;
            for (int j = 0; j < preceding; ++j)
                if (active[j].Ports.Overlaps(ports)) return true;
            return false;
        }

        var b = a.Batch;
        if (status(b.Node) != TerminalState.Ready) return 0;
        a.Ports.Clear();
        // Several addresses can share one physical receiver up to a relay.
        // Count the intended next hops, including any lost during this transfer.
        var first = Edge(b);
        bool multicast = b.Copies.Length > 1 && first.Line == null &&
            b.Copies.Any(c => links[c.Path[b.Hop]].To != first.To);
        double rate = 0;
        for (int i = 0; i < b.Copies.Length; i++)
        {
            if (a.Chances[i] < 0) continue;
            var edge = links[b.Copies[i].Path[b.Hop]];
            var link = status(edge.To) == TerminalState.Ready ? condition(edge) : default;
            double speed = Math.Min(rates[edge.Id], multicast ? link.SourceBytesPerSecond : link.BytesPerSecond);
            if (link.BytesPerSecond <= 0 || link.BytesPerSecond < speed || Busy(link.Ports))
            {
                a.Chances[i] = -1;
                continue;
            }
            if (link.Ports != null) a.Ports.UnionWith(link.Ports);
            rate = speed;
        }
        return rate;
    }

    public void Start()
    {
        if (waiting.Count == 0) return;
        RecheckRoutes();
        if (waiting.Count > 1) waiting.Sort(Compare);
        for (int i = 0; i < waiting.Count; i++)
        {
            var b = waiting[i];
            if (b.RecheckUs != long.MaxValue || b.Message.DeadlineUs <= NowUs) continue;
            var resources = Edge(b).Resources;
            if (occupied.Overlaps(resources) || startSender?.Invoke(b.Node) == false) continue;
            // Reserving TX power can starve a relay on the sender's own data bus.
            // Commit the queue removal only if a recipient remains reachable.
            var candidate = new Active(b, new double[b.Copies.Length], 0, NowUs, 0);
            double rate = Refresh(candidate, active.Count);
            if (rate <= 0)
            {
                if (startSender != null) stopSender?.Invoke(b.Node);
                continue;
            }
            occupied.UnionWith(resources);
            waiting.RemoveAt(i--);
            active.Add(candidate with { Rate = rate });
            Log(b, "sending", $"передача {b.Message.Bytes} байт", true);
        }
    }

    private void Release(int index, Action<Message, string> completed, bool whole)
    {
        var a = active[index];
        var b = a.Batch;
        releasedBytes += whole ? b.Message.Bytes : Progress(a);
        occupied.ExceptWith(Edge(b).Resources);
        active.RemoveAt(index);
        stopSender?.Invoke(b.Node);
        if (b.Hop == 0)
            foreach (var c in b.Copies) completed(b.Message, c.Target.Address);
    }

    public void Advance(long nowUs, Action<Message, string> completed,
        Func<TransportLink, double>? receiveChance = null)
    {
        if (nowUs < NowUs || nowUs > NextUs)
            throw new ArgumentOutOfRangeException(nameof(nowUs), "Пропущена граница события связи.");
        NowUs = nowUs;
        // Sample at final positions with the power grants of the elapsed span.
        // Releasing even one sender can power another device at this same instant.
        foreach (var a in active)
        {
            if (Finish(a) != NowUs) continue;
            for (int j = 0; j < a.Chances.Length; j++)
            {
                if (a.Chances[j] < 0) continue;
                var edge = links[a.Batch.Copies[j].Path[a.Batch.Hop]];
                a.Chances[j] = receiveChance?.Invoke(edge) ?? condition(edge).Success;
            }
        }

        for (int i = 0; i < active.Count; i++)
        {
            var a = active[i];
            if (Finish(a) != NowUs) continue;
            var b = a.Batch;
            Log(b, "sent", "передача завершена", true);
            Release(i--, completed, true);
            for (int j = 0; j < b.Copies.Length; ++j)
            {
                var c = b.Copies[j];
                var leg = b.Copies.Length == 1 ? b : b with { Copies = [c] };
                double chance = a.Chances[j];
                if (chance <= 0 || chance < 1 && random.NextDouble() >= chance)
                    Log(leg, "lost", "потеря при передаче");
                else
                    sent.Add(new(leg, After(Edge(leg).LatencyUs)));
            }
        }
    }

    public void Settle(Action<Message, string> completed, Action<Message, string> receive)
    {
        for (int i = 0; i < active.Count; i++)
        {
            var a = active[i];
            var b = a.Batch;
            bool expired = b.Message.DeadlineUs <= NowUs;
            double rate = expired ? 0 : Refresh(a, i);
            if (rate == 0)
            {
                if (expired) Log(b, "expired", "срок доставки истёк", true);
                // Only the local transmitter and its outgoing bus can report their own failure.
                else Log(b, "interrupted", "передача прервана", local: status(b.Node) != TerminalState.Ready ||
                    Edge(b).Line == null && dataPath?.Invoke(b.Node, true) == false);
                Release(i--, completed, false);
            }
            else if (rate != a.Rate)
                active[i] = a with { Rate = rate, SinceUs = NowUs, PriorBytes = Progress(a) };
        }

        for (int i = 0; i < waiting.Count; i++)
        {
            var b = waiting[i];
            if (b.Message.DeadlineUs <= NowUs) Log(b, "expired", "срок доставки истёк", true);
            else if (status(b.Node) == TerminalState.Destroyed) Log(b, "lost", "узел уничтожен");
            else continue;
            waiting.RemoveAt(i--);
            if (b.Hop == 0)
                foreach (var c in b.Copies) completed(b.Message, c.Target.Address);
        }

        for (int i = 0; i < sent.Count; i++)
        {
            var f = sent[i];
            var b = f.Batch;
            if (f.DueUs > NowUs && b.Message.DeadlineUs > NowUs) continue;
            sent.RemoveAt(i--);
            string node = Edge(b).To;
            var target = b.Copies[0].Target;
            if (b.Message.DeadlineUs <= NowUs) Log(b, "expired", "срок доставки истёк");
            else if (status(node) != TerminalState.Ready || dataPath?.Invoke(node, false) == false)
                Log(b, "lost", "приёмник недоступен");
            else if (node == target.Node)
            {
                Log(b, "received", "доставлено на интерфейс");
                receive(b.Message, target.Address);
            }
            else
            {
                var relay = b with { Node = node, Hop = b.Hop + 1, QueuedUs = NowUs };
                bool shared = waiting.Exists(other => Compatible(other, relay));
                long? slot = shared ? NowUs : Reserve(relay, b.Message.Bytes);
                if (slot == null) continue;
                Group(waiting, relay with { QueuedUs = slot.Value });
                Log(relay, "relay", "принято ретранслятором");
            }
        }
    }
}
