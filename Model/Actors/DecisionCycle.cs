namespace Nrtk;

// The model owns the group and clock. Async continuations publish only to their
// own attempt. Replacing a slot detaches even a process that ignores cancellation.
public sealed class DecisionCycle
{
    private sealed class Attempt(ProgramCall call)
    {
        public readonly ProgramCall Call = call;
        public readonly CancellationTokenSource Stop = new();
        public ProgramReply? Reply;
        public string? Error;
        public TimeSpan Received;
        public bool Reported;
        public bool WaitWithoutDeadline;
    }

    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);
    private readonly Guid session = Guid.NewGuid();
    private readonly TimeProvider clock;
    private readonly Func<string, IActorProgram> resolve;
    private readonly Action<ProgramCall, string>? failed;
    private readonly Dictionary<string, int> index = [];
    private readonly ProgramState[] states;
    private readonly Attempt?[] calls;
    private readonly Lock gate = new();
    private bool aborted, paused, recovering;
    private long waitingSince;
    private TimeSpan elapsed;

    public DecisionCycle(IReadOnlyList<ActorProfile> actors, Func<string, IActorProgram> resolve, DecisionMode mode,
        ProgramState[]? saved = null, TimeProvider? time = null, Action<ProgramCall, string>? failed = null)
    {
        this.resolve = resolve;
        this.failed = failed;
        clock = time ?? TimeProvider.System;
        Mode = mode;
        if (saved != null && saved.Length != actors.Count)
            throw new InvalidDataException("Состав программ не совпадает с сохранением.");
        states = new ProgramState[actors.Count];
        calls = new Attempt?[actors.Count];
        for (int i = 0; i < actors.Count; i++)
        {
            var profile = actors[i];
            profile.Program.Validate();
            index.Add(profile.Actor, i);
            string? initial = profile.Program.InitialMemory;
            if (saved != null && (saved[i]?.Actor != profile.Actor || (saved[i].Memory == null) != (initial == null)))
                throw new InvalidDataException($"Проверьте сохранённую память программы актора «{profile.Actor}».");
            states[i] = saved == null ? new(profile.Actor, initial) : saved[i];
        }
    }

    public DecisionMode Mode { get; }
    public bool Opened { get; private set; }
    public bool Waiting { get; private set; }
    public bool TechnicalPause { get; private set; }

    public bool Paused
    {
        get => paused;
        set
        {
            lock (gate)
            {
                if (paused == value) return;
                if (Waiting)
                {
                    if (value) elapsed = Waited;
                    else waitingSince = clock.GetTimestamp();
                }
                paused = value;
            }
        }
    }

    public TimeSpan Waited => !Waiting ? TimeSpan.Zero :
        paused ? elapsed : elapsed + clock.GetElapsedTime(waitingSince);

    public ProgramStatus[] Status
    {
        get
        {
            lock (gate)
                return calls.OfType<Attempt>().Select(a => new ProgramStatus(a.Call.Id, a.Reply != null, a.Error)).ToArray();
        }
    }

    public string? Memory(string actor) => states[index[actor]].Memory;

    internal void RejectAppliedReply(ProgramCall call)
    {
        lock (gate)
        {
            if (Opened) throw new InvalidOperationException("Нельзя отклонить ответ открытого цикла.");
            states[index[call.Id.Actor]] = new(call.Id.Actor, call.Memory);
        }
    }

    public ProgramState[] Capture() => Opened || aborted
        ? throw new InvalidOperationException("Сохранение доступно между завершёнными циклами.")
        : [.. states];

    public void Open(long cycle, IReadOnlyList<ActorView> readyInputs)
    {
        if (Opened || aborted || paused) throw new InvalidOperationException("Нельзя начать цикл решений.");
        Opened = true;
        recovering = false;
        foreach (var input in readyInputs)
        {
            int i = index[input.Actor];
            if (calls[i] != null) throw new InvalidOperationException("Повторный вызов актора в одном цикле.");
            var id = new CallId(session, cycle, input.Actor, 1);
            calls[i] = new Attempt(new ProgramCall(id, input, states[i].Memory));
        }
        foreach (var call in calls)
            if (call != null) _ = Decide(call);
    }

    private async Task Decide(Attempt attempt)
    {
        var call = attempt.Call;
        ProgramReply? reply = null;
        string? error = null;
        try
        {
            var program = resolve(call.Id.Actor);
            attempt.WaitWithoutDeadline = program.WaitWithoutDeadline;
            reply = await program.DecideAsync(call, attempt.Stop.Token).ConfigureAwait(false);
            if (reply?.Actions == null || reply.Reason == null || reply.Actions.Any(a =>
                a == null || a.Command?.Mechanical is { } op && !double.IsFinite(op.Target)))
                throw new InvalidDataException("Программа вернула некорректный ответ.");
            if ((reply.Memory == null) != (call.Memory == null))
                throw new InvalidDataException("Память в ответе не соответствует режиму программы.");
        }
        catch (Exception ex)
        {
            error = string.IsNullOrWhiteSpace(ex.Message) ? "Ошибка программы" : ex.Message;
        }
        lock (gate)
        {
            attempt.Received = Waited;
            attempt.Error = error;
            attempt.Reply = error == null ? reply : null;
        }
    }

    public void ReachBoundary()
    {
        if (!Opened || Waiting) throw new InvalidOperationException("Нет незавершённого интервала.");
        lock (gate)
        {
            elapsed = TimeSpan.Zero;
            waitingSince = clock.GetTimestamp();
            Waiting = true;
        }
    }

    // Called under gate before an attempt can be replaced or discarded.
    private void ReportFailures()
    {
        foreach (var a in calls)
            if (a is { Error: not null, Reported: false })
            {
                a.Reported = true;
                failed?.Invoke(a.Call, a.Error);
            }
    }

    public DecisionResult[]? Collect()
    {
        lock (gate)
        {
            if (!Waiting) return null;
            // Decide by receipt, not by the frame that happened to poll. A timely
            // failure in either mode keeps the whole group open past the deadline.
            bool expired = Waited >= Limit;
            bool missing = calls.Any(a => a is { Reply: null });
            bool finiteMissing = calls.Any(a => a is { Reply: null, WaitWithoutDeadline: false });
            if (Mode == DecisionMode.Comparison && expired && finiteMissing ||
                calls.Any(a => a?.Error != null && (a.WaitWithoutDeadline || a.Received <= Limit)))
                recovering = true;
            TechnicalPause = recovering && missing;
            if (TechnicalPause) ReportFailures();
            bool unboundedMissing = calls.Any(a => a is { Reply: null, WaitWithoutDeadline: true });
            if (paused || TechnicalPause || missing && (!expired || unboundedMissing)) return null;

            var results = new List<DecisionResult>();
            for (int i = 0; i < calls.Length; i++)
            {
                if (calls[i] is not { } a) continue;
                var reply = recovering || a.WaitWithoutDeadline || a.Received <= Limit ? a.Reply : null;
                if (reply != null)
                {
                    if (reply.Memory != states[i].Memory)
                        states[i] = new(a.Call.Id.Actor, reply.Memory);
                    a.Stop.Dispose();
                }
                else
                    _ = a.Stop.CancelAsync();
                results.Add(new(a.Call, reply));
                calls[i] = null;
            }
            Opened = Waiting = false;
            return results.ToArray();
        }
    }

    public bool Retry(string actor)
    {
        Attempt retry;
        lock (gate)
        {
            if (!TechnicalPause || !index.TryGetValue(actor, out int i) || calls[i] is not { Reply: null } pending)
                return false;
            ReportFailures();
            var id = pending.Call.Id;
            retry = new(pending.Call with { Id = id with { Attempt = id.Attempt + 1 } });
            calls[i] = retry;
            _ = pending.Stop.CancelAsync();
        }
        _ = Decide(retry);
        return true;
    }

    // A late reply may have completed recovery while the user was confirming.
    internal bool StopRecovery(bool missingProgram)
    {
        lock (gate)
        {
            bool unresolved = Opened ? TechnicalPause && calls.Any(a => a is { Reply: null }) : missingProgram;
            if (aborted || !unresolved) return false;
            Abort();
            return true;
        }
    }

    public void Abort() => Cancel(true);

    // A goal closes the group regardless of reply timing. Keep only the issued inputs.
    internal ProgramCall[] Discard() => Cancel(false);

    private ProgramCall[] Cancel(bool abort)
    {
        lock (gate)
        {
            aborted |= abort;
            if (!abort) ReportFailures();
            var discarded = abort ? [] : calls.OfType<Attempt>().Select(a => a.Call).ToArray();
            foreach (var a in calls)
                if (a != null) _ = a.Stop.CancelAsync();
            Array.Clear(calls);
            TechnicalPause = Opened = Waiting = false;
            return discarded;
        }
    }
}
