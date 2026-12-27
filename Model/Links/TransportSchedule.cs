namespace Nrtk;

internal sealed partial class Transport
{
    public bool CanReach(string from, string to) =>
        nodes.ContainsKey(from) && nodes.ContainsKey(to) && Route(from, to, 1).Length > 0;

    private void RecheckRoutes()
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

    private static int Compare(Batch x, Batch y)
    {
        int order = x.QueuedUs.CompareTo(y.QueuedUs);
        if (order == 0) order = x.Message.Id.CompareTo(y.Message.Id);
        if (order == 0) order = x.Attempt.CompareTo(y.Attempt);
        if (order == 0) order = string.CompareOrdinal(x.Copies[0].Target.Address, y.Copies[0].Target.Address);
        return order;
    }

    // A lost receiver cannot rejoin midway. In multicast its loss does not
    // change the rate of other copies, which share the transmitter's profile.
    private double Refresh(Batch b, double[] chances)
    {
        if (status(b.Node) != TerminalState.Ready) return 0;
        double rate = 0;
        for (int i = 0; i < b.Copies.Length; i++)
        {
            if (chances[i] < 0) continue;
            var edge = links[b.Copies[i].Path[b.Hop]];
            var link = status(edge.To) == TerminalState.Ready ? condition(edge) : default;
            if (link.BytesPerSecond <= 0)
                chances[i] = -1;
            else if (rate == 0)
            {
                double cap = b.Copies.Length > 1 && edge.Line == null
                    ? link.SourceBytesPerSecond : link.BytesPerSecond;
                rate = Math.Min(rates[edge.Id], cap);
            }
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
            var chances = new double[b.Copies.Length];
            double rate = Refresh(b, chances);
            if (rate <= 0)
            {
                if (startSender != null) stopSender?.Invoke(b.Node);
                continue;
            }
            occupied.UnionWith(resources);
            waiting.RemoveAt(i--);
            active.Add(new(b, chances, rate, NowUs, 0));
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
            double rate = expired ? 0 : Refresh(b, a.Chances);
            if (rate == 0)
            {
                if (expired) Log(b, "expired", "срок доставки истёк", true);
                else Log(b, "interrupted", "передача прервана");
                Release(i--, completed, false);
            }
            else if (rate != a.Rate)
                active[i] = new(b, a.Chances, rate, NowUs, Progress(a));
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
            else if (status(node) != TerminalState.Ready) Log(b, "lost", "приёмник недоступен");
            else if (node == target.Node)
            {
                Log(b, "received", "доставлено на интерфейс");
                receive(b.Message, target.Address);
            }
            else
            {
                var relay = b with { Node = node, Hop = b.Hop + 1, QueuedUs = NowUs };
                if (Available(node) < b.Message.Bytes && !waiting.Exists(other => Compatible(other, relay)))
                    Log(relay, "overflow", "очередь ретранслятора заполнена");
                else
                {
                    Group(waiting, relay);
                    Log(relay, "relay", "принято ретранслятором");
                }
            }
        }
    }
}
