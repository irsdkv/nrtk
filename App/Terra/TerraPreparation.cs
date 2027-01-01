namespace Nrtk;

// Only the private pre-battle draft changes here. No simulated clock is advanced
// and no prepared operator order is sent before the final state is frozen.
internal sealed class TerraPreparation : IDisposable
{
    readonly Episode source;
    readonly Dictionary<string, DetachmentSetup[]> detachments = [];
    readonly Dictionary<string, long> revisions = [];
    readonly Dictionary<string, long> ready = [];
    readonly Dictionary<string, int> research = [];
    Episode draft;

    public TerraPreparation(Episode source)
    {
        this.source = source;
        Scenario = source.Scenario;
        if (Scenario.CommandPreparationResearchCalls < 0)
            throw new InvalidDataException("Число исследовательских вызовов не может быть отрицательным.");
        draft = source.CreateCommandPreparationDraft(Scenario);
    }

    public Scenario Scenario { get; private set; }
    public Episode Episode => draft;
    public long Revision(string actor) => revisions.GetValueOrDefault(actor);
    public bool IsReady(string actor) => ready.TryGetValue(actor, out long value) && value == Revision(actor);
    public bool AllReady => Scenario.Actors.Where(a => TerraGame.IsTerra(a.Program)).All(a => IsReady(a.Actor));
    public void Ready(string actor) => ready[actor] = Revision(actor);

    // The accepted public plan is local knowledge of its author. It neither
    // sends mail nor changes the confirmed preparation inputs/readiness.
    public void RecordPlan(string actor, string text)
    {
        long number = Scenario.CommandPreparationMessages.Select(m => m.Number).DefaultIfEmpty().Max() + 1;
        var plan = Scenario with { CommandPreparationMessages = [.. Scenario.CommandPreparationMessages,
            new(number, actor, actor, "plan", text)] };
        var nextDraft = source.CreateCommandPreparationDraft(plan);
        var previous = draft;
        Scenario = plan; draft = nextDraft;
        previous.Dispose();
    }
    public DetachmentSetup[] Detachments(string commander) => detachments.GetValueOrDefault(commander) ?? [];
    public CommandPreparationMessage[] Messages(string actor) => [.. Scenario.CommandPreparationMessages
        .Where(m => m.Recipient == actor || m.Sender == actor)];

    public void SendMessage(string sender, string recipient, string text, string kind = "message")
    {
        var sourceActor = Scenario.Actors.Single(a => a.Actor == sender);
        if (!Scenario.Actors.Any(a => a.Actor == recipient && a.Side == sourceActor.Side && TerraGame.IsTerra(a.Program)) ||
            !sourceActor.Addresses.Any(a => a.Address == recipient) || string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Укажите адрес доступного штаба своей стороны и непустое сообщение.");
        long number = Scenario.CommandPreparationMessages.Select(m => m.Number).DefaultIfEmpty().Max() + 1;
        var plan = Scenario with { CommandPreparationMessages = [.. Scenario.CommandPreparationMessages,
            new(number, sender, recipient, kind, text)] };
        var nextDraft = source.CreateCommandPreparationDraft(plan);
        var oldDraft = draft;
        Scenario = plan;
        draft = nextDraft;
        revisions[recipient] = Revision(recipient) + 1;
        oldDraft.Dispose();
    }

    public bool Research(string actor)
    {
        int used = research.GetValueOrDefault(actor);
        if (Scenario.CommandPreparationResearchCalls is { } limit && used >= limit) return false;
        research[actor] = used + 1;
        return true;
    }

    public void SetDetachments(string commander, DetachmentSetup[] next)
    {
        if (next.Length > 5) throw new InvalidDataException("У стороны может быть не более пяти лейтенантов.");
        var leader = Scenario.Actors.Single(a => a.Actor == commander && TerraGame.IsTerra(a.Program) && a.Superior == null);
        var normalized = next.Select(d => d with
        {
            Leader = d.Leader with { Side = leader.Side, Superior = commander, Role = ActorRole.Leader,
                Program = TerraGame.LieutenantProgram(leader.Program), OpponentFileSha256 = leader.OpponentFileSha256 }
        }).ToArray();
        var previous = Detachments(commander);
        var plan = CommandPreparation.Organize(Scenario, commander, normalized);
        var nextDraft = source.CreateCommandPreparationDraft(plan);
        var before = previous.ToDictionary(d => d.Leader.Actor, d => Nrtk.Scenario.Write(d));
        var after = normalized.ToDictionary(d => d.Leader.Actor, d => Nrtk.Scenario.Write(d));
        var changed = before.Keys.Concat(after.Keys).Distinct()
            .Where(actor => before.GetValueOrDefault(actor) != after.GetValueOrDefault(actor)).Append(commander).ToArray();
        var oldDraft = draft;
        detachments[commander] = normalized;
        Scenario = plan;
        draft = nextDraft;
        foreach (string actor in changed)
            revisions[actor] = Revision(actor) + 1;
        oldDraft.Dispose();
    }

    public void AssignMission(string commander, string lieutenant, string instructions)
    {
        if (string.IsNullOrWhiteSpace(instructions)) throw new InvalidDataException("Личное задание не может быть пустым.");
        var list = Detachments(commander);
        if (!list.Any(d => d.Leader.Actor == lieutenant)) throw new InvalidDataException("Лейтенант не подчинён этому штабу.");
        SetDetachments(commander, list.Select(d => d.Leader.Actor != lieutenant ? d : d with
        {
            Leader = d.Leader with { InitialInfo = instructions, Charter = instructions }
        }).ToArray());
    }

    public void AssignFunction(string actor, Handover order)
    {
        var plan = CommandPreparation.AssignFunction(Scenario, actor, order);
        var nextDraft = source.CreateCommandPreparationDraft(plan);
        var affected = new HashSet<string> { actor };
        var previous = Scenario.Functions.FirstOrDefault(f => f.Vehicle == order.Vehicle && f.Function == order.Function);
        foreach (string? id in new[] { previous?.Actor, order.Candidate, actor })
            if (id != null && Scenario.Actors.FirstOrDefault(a => a.Actor == id) is { } owner)
            {
                if (TerraGame.IsTerra(owner.Program)) affected.Add(owner.Actor);
                if (owner.Superior is { } superior) affected.Add(superior);
            }
        var oldDraft = draft;
        Scenario = plan;
        draft = nextDraft;
        foreach (string id in affected) revisions[id] = Revision(id) + 1;
        oldDraft.Dispose();
    }

    public Episode Freeze(PreparedCommandActions[]? actions = null)
    {
        if (!AllReady) throw new InvalidOperationException("Все действующие штабы должны подтвердить актуальные вводные.");
        return source.PreparedCommandOrganization(Scenario with { CommandPreparedActions = actions ?? [] });
    }

    public void Dispose() => draft.Dispose();
}
