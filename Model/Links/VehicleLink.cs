namespace Nrtk;

public sealed record RadioProfile(int BytesPerSecond, int CommandBytes, int ReadingBytes,
    long LatencyUs, long LifetimeUs, int QueueBytes)
{
    public void Validate()
    {
        if (BytesPerSecond <= 0 || CommandBytes <= 0 || ReadingBytes <= 0 ||
            LatencyUs < 0 || LifetimeUs <= 0 || QueueBytes < Math.Max(CommandBytes, ReadingBytes))
            throw new ArgumentException("Проверьте скорость, объёмы, задержку и срок доставки радиосвязи.");
    }
}

// One fixed operator and vehicle. Only completed transmissions enter the latency queue.
public sealed class VehicleLink(string actor, string vehicle, RadioProfile profile, Journal journal)
{
    private readonly Direction<Command> commands = new(actor, vehicle, profile, profile.CommandBytes, journal);
    private readonly Direction<Reading> readings = new(vehicle, actor, profile, profile.ReadingBytes, journal);
    private readonly Dictionary<long, Command> operations = new();
    private long now;

    public sealed record Item<T>(T Value, long Deadline, string Name, long? CommandId);
    public sealed record Flight<T>(Item<T> Item, long Due);
    public sealed record Channel<T>(Item<T>[] Waiting, Item<T>? Active, long Finish, double Rate, Flight<T>[] Sent);
    public sealed record State(long NowUs, Channel<Command> Commands, Channel<Reading> Readings, Command[] Operations);

    public State Capture() => new(now, commands.Capture(), readings.Capture(), operations.Values.ToArray());

    public void Restore(State state)
    {
        now = state.NowUs;
        operations.Clear();
        foreach (var command in state.Operations)
        {
            if (command.Actor != actor || command.Vehicle != vehicle || !operations.TryAdd(command.Id, command))
                throw new InvalidDataException("Повреждён список команд соединения.");
        }
        commands.Restore(state.Commands, now);
        readings.Restore(state.Readings, now);
    }

    public bool Transmitting => readings.Active;
    public long NextUs => Math.Min(commands.NextUs, readings.NextUs);

    public void Send(Command command)
    {
        if (FirstRequest(command))
            commands.Enqueue(now, command, $"Команда №{command.Id}", command.Id);
    }

    public void Local(Command command, Action<Command> admit)
    {
        if (!FirstRequest(command)) return;
        journal.Add(now, "local", actor, $"Команда №{command.Id} передана на борту {vehicle}", command.Id);
        admit(command);
    }

    private bool FirstRequest(Command command)
    {
        if (command.Actor != actor || command.Vehicle != vehicle)
            throw new ArgumentException("Команда не соответствует участникам соединения.");
        if (operations.TryAdd(command.Id, command)) return true;

        bool duplicate = operations[command.Id] == command;
        journal.Add(now, duplicate ? "duplicate" : "conflict", actor,
            duplicate ? "Повтор команды" : "Повтор номера с изменённой командой", command.Id, actor);
        return false;
    }

    public void Send(Reading reading)
    {
        if (reading.Self.Vehicle != vehicle)
            throw new ArgumentException("Снимок другой машины.");
        readings.Enqueue(now, reading, $"Снимок №{reading.Self.Sequence}", replace: true);
    }

    // The two directions have separate budgets. Use the widest available
    // directed path, never sum parallel routes into a new radio capacity.
    public static double DataRate(AssemblyDesign design, string from, string to, Func<string, bool> available)
    {
        if (!available(from)) return 0;
        var rates = new Dictionary<string, double> { [from] = double.PositiveInfinity };
        var pending = new Queue<string>();
        pending.Enqueue(from);
        while (pending.TryDequeue(out var id))
        {
            foreach (var edge in design.Connections)
            {
                if (edge.Service != Service.Data || edge.From != id || !available(edge.To)) continue;
                double limit = Math.Min(design.PortOf(id, edge.FromPort).BytesPerSecond,
                    design.PortOf(edge.To, edge.ToPort).BytesPerSecond);
                double rate = Math.Min(rates[id], limit);
                if (rate <= rates.GetValueOrDefault(edge.To)) continue;
                rates[edge.To] = rate;
                if (edge.To != to) pending.Enqueue(edge.To);
            }
        }
        return rates.GetValueOrDefault(to);
    }

    // The episode settles energy for the elapsed interval before applying availability changes.
    public void Advance(long nowUs, bool radioAvailable, bool returnEnabled,
        Action<Command> admit, Action<Reading> receive, bool startQueued = true,
        double commandRate = double.PositiveInfinity, double readingRate = double.PositiveInfinity)
    {
        if (nowUs < now || nowUs > NextUs)
            throw new ArgumentOutOfRangeException(nameof(nowUs), "Пропущена граница события связи.");
        now = nowUs;
        // A completed return transmission releases its power before command admission.
        readings.Advance(now, radioAvailable && returnEnabled && readingRate > 0, true, receive, startQueued, readingRate);
        bool forward = radioAvailable && commandRate > 0;
        commands.Advance(now, forward, forward, admit, startQueued, commandRate);
    }

    private sealed class Direction<T>(string from, string to, RadioProfile profile, int bytes, Journal journal)
    {
        private Queue<Item<T>> waiting = new();
        private Queue<Flight<T>> sent = new();
        private Item<T>? active;
        private long finish;
        private double activeRate;

        public Channel<T> Capture() => new(waiting.ToArray(), active, finish, activeRate, sent.ToArray());

        public void Restore(Channel<T> state, long now)
        {
            waiting = new(state.Waiting);
            active = state.Active;
            finish = state.Finish;
            activeRate = state.Rate;
            sent = new(state.Sent);
            if (active != null && (activeRate <= 0 || activeRate > profile.BytesPerSecond) ||
                NextUs <= now || waiting.Count > profile.QueueBytes / bytes ||
                waiting.Zip(waiting.Skip(1)).Any(pair => pair.First.Deadline > pair.Second.Deadline) ||
                sent.Zip(sent.Skip(1)).Any(pair => pair.First.Due > pair.Second.Due))
                throw new InvalidDataException("Повреждены сроки или очередь передачи.");
        }

        public bool Active => active != null;
        public long NextUs
        {
            get
            {
                long next = active == null ? long.MaxValue : Math.Min(finish, active.Deadline);
                if (waiting.TryPeek(out var head)) next = Math.Min(next, head.Deadline);
                if (sent.TryPeek(out var flight)) next = Math.Min(next, flight.Due);
                return next;
            }
        }

        public void Enqueue(long now, T value, string name, long? commandId = null, bool replace = false)
        {
            // Every item in a direction has the same size. Only the pending reading is replaceable.
            if (replace && waiting.TryDequeue(out var previous))
                Log(now, previous, "replaced", "заменён новым снимком");
            if (waiting.Count >= profile.QueueBytes / bytes)
            {
                journal.Add(now, "overflow", from, $"{name} → {to}. Очередь заполнена", commandId,
                    commandId.HasValue ? from : null);
                return;
            }
            var item = new Item<T>(value, checked(now + profile.LifetimeUs), name, commandId);
            waiting.Enqueue(item);
            journal.Add(now, "queued", from, $"{name} → {to}. В очереди", commandId,
                commandId.HasValue ? from : null);
        }

        public void Advance(long now, bool connected, bool receiverReady, Action<T> receive, bool startQueued,
            double rate)
        {
            if (active != null && finish == now)
            {
                long due = Math.Min(active.Deadline, checked(now + profile.LatencyUs));
                sent.Enqueue(new(active, due));
                Log(now, active, "sent", "передача завершена", local: true);
                active = null;
            }
            // A slower replacement path cannot sustain an in-progress transfer.
            // Already sent records keep their latency deadlines.
            if (active != null && (now >= active.Deadline || !connected || rate < activeRate))
            {
                if (now >= active.Deadline) Expire(now, active, local: true);
                else Log(now, active, "interrupted", "передача прервана");
                active = null;
            }
            while (waiting.TryPeek(out var item) && now >= item.Deadline)
                Expire(now, waiting.Dequeue(), local: true);

            while (sent.TryPeek(out var flight) && flight.Due == now)
            {
                var arrived = sent.Dequeue().Item;
                if (now >= arrived.Deadline) Expire(now, arrived, local: false);
                else if (!receiverReady) Log(now, arrived, "lost", "приёмник недоступен");
                else
                {
                    Log(now, arrived, "received", "доставлено");
                    receive(arrived.Value);
                }
            }

            if (startQueued && connected && active == null && waiting.TryDequeue(out active))
            {
                activeRate = Math.Min(rate, profile.BytesPerSecond);
                double duration = Math.Ceiling(bytes * 1_000_000d / activeRate);
                finish = duration > active.Deadline - now ? long.MaxValue : checked(now + (long)duration);
                Log(now, active, "sending", $"передача {bytes} байт", local: true);
            }
        }

        private void Expire(long now, Item<T> item, bool local) =>
            Log(now, item, "expired", "срок доставки истёк", local);

        private void Log(long now, Item<T> item, string kind, string detail, bool local = false) =>
            journal.Add(now, kind, from, $"{item.Name} → {to}. {detail}", item.CommandId,
                local && item.CommandId.HasValue ? from : null);
    }
}
