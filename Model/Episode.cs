using System.Text.Json.Serialization;
using static System.FormattableString;

namespace Nrtk;

public sealed record Outcome(string Side, bool Achieved, string Reason)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MaterialScore? Material { get; init; }
}
public sealed partial record Machine(string Vehicle, string Side, Pose Pose, long EnergyUj, int Charges,
    bool Drive, bool Camera, bool Payload, double Durability, bool HasBattery = true, bool HasPayload = true,
    double Z = 0, string Skin = "", bool Wing = false)
{
    public Point? Guidance { get; init; }
}

public sealed partial class Episode : IDisposable
{
    private const long Second = 1_000_000;
    private const long MaxStepUs = Second / 10;
    private readonly Journal journal;
    private readonly EpisodeRandom random;
    // The roster holds the same instances through storage and transport.
    // Only a deployed machine acts. Loose parts can outlast its deployment.
    private readonly BattleUnit[] roster;
    private BattleUnit[] units;
    private readonly Dictionary<string, BattleUnit> machines;
    private readonly Dictionary<string, ActorProfile> actors;
    private readonly Dictionary<string, Knowledge> knowledge;
    private readonly MapBrief mapBrief;
    private readonly Dictionary<string, GoalBrief> sideGoals;
    private readonly Dictionary<string, GoalBrief?> objectives;

    private ActorProfile Actor(string actor) => actors[actor];
    private BattleUnit Unit(string vehicle) => machines[vehicle];
    private Knowledge KnowledgeOf(string actor) => knowledge[actor];
    private bool Local(string actor, string vehicle) => Actor(actor) is { Local: true } a && a.Vehicle == vehicle;

    private readonly List<PendingEffect> effects = [];
    private readonly long cutUs;
    private long boundaryUs;
    private long sampleUs;
    private double budgetUs;

    public static Episode Load(string catalogJson, string scenarioJson, long? cutReturnUs = null) =>
        new(Scenario.Read<Catalog>(catalogJson), Scenario.Read<Scenario>(scenarioJson), cutReturnUs, draft: true);

    private Episode(Catalog catalog, Scenario scenario, long? cutReturnUs, SavedBattle? saved = null,
        Journal? history = null, bool draft = false)
    {
        journal = history ?? new();
        Scenario = scenario;
        Terrain = new(scenario.Map);
        var builds = scenario.Resolve(catalog, Terrain);
        Fields = new(scenario.Sites, Terrain, scenario.DurationUs);
        roster = scenario.Vehicles.Select((v, i) => new BattleUnit(scenario.SideOf(v.Vehicle), v, builds[i], Terrain)).ToArray();
        machines = roster.ToDictionary(u => u.Vehicle);
        foreach (var group in scenario.Actors.Where(a => a.Local && !a.Human).GroupBy(a => a.Vehicle))
            Unit(group.Key).OnboardPrograms = [.. group.Select(a => a.Actor)];
        foreach (var item in scenario.Stock.Where(i => i.Kind == StockKind.Equipment))
        {
            var reserve = Unit(item.Id);
            if (reserve.Launch.Mount != null)
                throw new InvalidDataException($"Машина на складе «{item.Id}» не может стоять на носителе.");
            reserve.Present = reserve.Ready = false;
        }
        units = roster.Where(u => u.Present).ToArray();
        actors = scenario.Actors.ToDictionary(a => a.Actor);
        knowledge = scenario.Actors.ToDictionary(a => a.Actor, a => new Knowledge(a));
        mapBrief = new(Terrain.MapId, scenario.Environment.StartSecond, scenario.DurationUs);
        sideGoals = scenario.Goals.ToDictionary(g => g.Side, g => GoalBrief.Declare(scenario, g));
        objectives = scenario.Actors.ToDictionary(a => a.Actor, a => sideGoals[a.Side].For(a, scenario.CommandModel));
        InitializeCommandContest();
        if (scenario.Contest?.Kind == BattleKind.Flag) flag = new();
        PlaceUnits(draft);

        if (cutReturnUs < 0)
            throw new ArgumentOutOfRangeException(nameof(cutReturnUs));
        cutUs = cutReturnUs ?? long.MaxValue;
        random = saved == null ? new EpisodeRandom(scenario.Seed) : new EpisodeRandom(saved.Random);
        nodes = scenario.Terminals.Length == 0 ? Terminals.Defaults(roster, scenario.Actors) : scenario.Terminals;
        terminals = new(nodes, roster, Terrain, journal, OtherBodies);
        transport = CreateTransport();
        ValidateServices();
        foreach (var u in roster)
            if (u.Build.RemoteNodes != null) u.RemoteProblem = terminals.RadioProblem;
        delivery = new(scenario, transport, journal, () => NowUs, terminals.Resolve, Deliver,
            (message, recipient, result) =>
            {
                board!.Reply(message, result);
                ReplyOperatorOrderDelivery(message, recipient);
                ReplyCommandReports(message, recipient, result);
            }, SharedStation);
        board = new(scenario, journal, delivery, actor => controls!.KnownPermissions(actor));
        staff = new(scenario, journal, () => NowUs,
            scenario.Stock.Where(i => i.Kind == StockKind.Person).Select(i => i.Id));
        foreach (var person in scenario.Personnel())
        {
            if (person.Vehicle is not { } id) continue;
            var unit = Unit(id);
            if (!unit.Present || unit.Payload.Destroyed(unit.Design.Root.Id))
                throw new InvalidDataException($"Нельзя разместить «{person.Id}» на отсутствующей или разрушенной машине.");
        }
        foreach (var u in roster)
        {
            u.Payload.RootDestroyed = () => staff.Lose(u.Vehicle);
            if (u.Equipment.Options.Any(o => o.Effect.Delivery.Mode == DeliveryMode.Drop))
                u.Mechanics.BeforeRelease = (part, at) => PayDrop(u, part, at);
        }
        controls = new(scenario, Unit, Local, delivery, journal, () => NowUs, ApplyPermission, ReadPermission, staff);
        ValidateQueueCapacity();
        catalog = catalog.ForScenario(scenario);
        stock = new(scenario, catalog, controls.Allowed, staff, journal, () => NowUs,
            (actor, warehouse) => SameStation(warehouse, actor),
            order => Supply.Check(scenario, order, catalog), item => scenario.Recipients(item, catalog),
            CheckCommandStock, AcceptedCommandStock, ValidateOperatorStockAuthority, NotifyOperatorStock);
        supply = new(scenario, stock, Unit, TryEnter, SetReady, TryLeave, journal, () => NowUs);
        works = new(scenario, Unit, staff, stock, journal, () => NowUs, OnPartReplaced);
        InitializeCommandOrganization();
        InitializeCommandIntelligence();
        InitializeOperatorOrders(saved);
        if (scenario.Budget != null) TrackLosses();
        Cycle = new(scenario.Actors, ResolveProgram, scenario.Mode, saved?.Programs, failed: ProgramFailed);
        foreach (var actor in scenario.Actors)
            if (!actor.Program.External) ReferenceProgram.Validate(actor.Program, Cycle.Memory(actor.Actor));
        if (saved != null)
        {
            Restore(saved);
            return;
        }
        journal.Add(0, "start", Terrain.MapId, $"Начало боя · генератор {scenario.Seed} · {RunDescription}");
        staff.Start();
        stock.Refresh();
        works.Start();
        ProcessEvents();
    }

    public void Dispose()
    {
        Cycle.Abort();
        journal.Dispose();
    }

    public Scenario Scenario { get; }
    public string? PlayerSide => Scenario.PlayerSide;
    public Terrain Terrain { get; }
    public FieldEffects Fields { get; }
    public IReadOnlyList<Machine> Machines => units.Select(u => u.Inspect()).ToArray();
    public IReadOnlyList<Entry> Events => journal.Entries;
    public IReadOnlyList<Entry> EventsFor(string actor) => journal.For(actor);
    private Outcome[] actualResults = [];
    public IReadOnlyList<Outcome> Results { get; private set; } = [];
    public long NowUs { get; private set; }
    public bool Finished => Results.Count != 0;
    public bool TechnicallyStopped { get; private set; }
    public bool EndedEarly => Finished && NowUs < Scenario.DurationUs;
    public bool CanSave => !TechnicallyStopped && !Cycle.Opened &&
        CommandRuntimeBusy?.Invoke() != true && !commandIntelligence.Values.Any(s => s.Window != null) &&
        (Finished || NowUs == boundaryUs);
    public Action? CommandRuntimePump { get; set; }
    public Func<bool>? CommandRuntimeBusy { get; set; }
    public bool Paused { get => Cycle.Paused; set => Cycle.Paused = value; }
    public double Speed { get; set; } = 1;

    // Rendering contributes a budget. Neither a short frame nor a pause splits a model step.
    public void Advance(double realSeconds, bool stopForSave = false, Func<bool>? yieldAfterStep = null)
    {
        CommandRuntimePump?.Invoke();
        if (Cycle.Waiting)
        {
            ReleaseGroup();
            return;
        }
        if (Paused || Finished || TechnicallyStopped || stopForSave && CanSave) return;
        if (!double.IsFinite(realSeconds) || realSeconds < 0 || !double.IsFinite(Speed) || Speed <= 0)
            throw new ArgumentOutOfRangeException();
        budgetUs += realSeconds * Speed * Second;
        while (!Finished)
        {
            long elapsed = PlanStep();
            if (elapsed > budgetUs + 1e-6) break;
            budgetUs -= elapsed;
            Move(elapsed);
            ProcessEvents();
            if (Cycle.Waiting || stopForSave && CanSave)
            {
                budgetUs = 0;
                break;
            }
            if (yieldAfterStep?.Invoke() == true)
            {
                // Playback may fall behind its requested rate, but never skip
                // model events or carry a long catch-up run into later frames.
                budgetUs = Math.Min(budgetUs, MaxStepUs);
                break;
            }
        }
    }

    public void RunToEnd()
    {
        if (Paused || TechnicallyStopped) return;
        while (!Finished)
        {
            CommandRuntimePump?.Invoke();
            if (Cycle.Waiting)
            {
                ReleaseGroup();
                if (Cycle.TechnicalPause && Cycle.Status.Any(s => s.Error != null)) return;
                if (Cycle.Waiting) Thread.Sleep(1);
                continue;
            }
            Move(PlanStep());
            ProcessEvents();
        }
    }

    private long NextBoundaryUs => NowUs != boundaryUs ? boundaryUs :
        Scenario.DurationUs - NowUs < Scenario.IntervalUs ? long.MaxValue : NowUs + Scenario.IntervalUs;

    public Obstacle[] Footprint(string vehicle) => Unit(vehicle).Present ? Unit(vehicle).Bodies() : [];
    public Obstacle[] Loose(string vehicle) => [.. Detached(vehicle).Select(p => p.Body)];

    private IEnumerable<BattleUnit> FieldOwners => roster.Where(u => u.PartsOnMap);

    private Obstacle[] OtherBodies(BattleUnit u) => [.. Occupied(u)];

    private List<Obstacle> Occupied(BattleUnit u, Dictionary<Obstacle, string>? owners = null)
    {
        List<Obstacle> occupied = [.. Fields.Obstacles];
        foreach (var other in FieldOwners)
        {
            if (other == u) continue;
            foreach (var body in (other.Present ? other.Bodies() : []).Concat(other.Mechanics.LooseBodies))
            {
                occupied.Add(body);
                owners?.Add(body, other.Vehicle);
            }
        }
        return occupied;
    }

    private Obstacle[] Obstacles() => [.. Fields.Obstacles, .. FieldOwners.SelectMany(u => u.Mechanics.LooseBodies)];

    private long PlanStep()
    {
        long next = Math.Min(Scenario.DurationUs, Math.Min(NextBoundaryUs, sampleUs));
        next = Math.Min(next, Math.Min(Fields.NextUs, NextLinkEvent()));
        next = Math.Min(next, Math.Min(staff.NextUs, supply.NextUs));
        next = Math.Min(next, Math.Min(works.NextUs, NextServiceUs()));
        if (cutUs > NowUs) next = Math.Min(next, cutUs);
        foreach (var effect in effects) next = Math.Min(next, effect.DueUs);
        var obstacles = Obstacles();
        foreach (var u in roster)
        {
            next = Math.Min(next, u.Payload.NextUs);
            if (!u.Present) continue;
            u.Power = u.Allocate();
        }
        long step = Math.Min(next - NowUs, MaxStepUs);
        if (heldSinceUs != null) step = Math.Min(step, CaptureUs - HeldUs);
        long elapsed = terminals.LimitInterval(step);

        // A turn, terrain change or battery cutoff on either machine shortens the
        // common step. Recalculate both actual draws for that shorter segment.
        long reopenTo = elapsed;
        bool reopened = false;
        BattleUnit[]? limitedDrives = null;
        Dictionary<BattleUnit, Touch[]>? held = null;
        IReadOnlyDictionary<BattleUnit, Touch[]>? knownHeld = null;
        while (true)
        {
            long proposed = elapsed;
            elapsed = ProposeMotion(proposed, obstacles, out bool driveBound, held, knownHeld);
            if (Scenario.Contest != null && elapsed == proposed) elapsed = LimitContest(elapsed);
            if (elapsed < proposed)
            {
                if (!driveBound) reopenTo = Math.Min(reopenTo, elapsed);
                else if (!reopened)
                {
                    limitedDrives = units.Where(u => u.Path.IntervalUs == elapsed &&
                        u.Motion.IntervalUs == elapsed && Contacts.HoldableDrive(u)).ToArray();
                    held ??= [];
                }
                continue;
            }
            // A cancelled turn is not a completed motion event. Retry once,
            // retaining every real clock limit and every unheld endpoint.
            if (!reopened && held is { Count: > 0 } && reopenTo > elapsed &&
                limitedDrives is { Length: > 0 } && limitedDrives.All(held.ContainsKey))
            {
                knownHeld = held;
                held = null;
                reopened = true;
                elapsed = reopenTo;
                continue;
            }
            return elapsed;
        }
    }

    private void Move(long elapsed)
    {
        // Freeze inputs only when the first segment actually starts. A short
        // frame, save or pause at the boundary must not open a decision.
        if (NowUs == boundaryUs)
        {
            boundaryUs = NextBoundaryUs;
            if (boundaryUs != long.MaxValue)
                Cycle.Open(NowUs / Scenario.IntervalUs + 1, DecisionInputs());
        }
        ObserveRadio(nodes.Where(n => transport.Emitting(n.Id)).Select(n => terminals.Endpoint(n.Id)));
        NowUs += elapsed;
        foreach (var u in units)
        {
            var before = u.Equipment.Sources;
            u.Power.Consume(elapsed, u.Watts);
            if (u.Actuator != null) u.Mechanics.Commit(u.Actuator);
            u.Position = u.Path.End;
            u.Velocity = u.Path.After;
            foreach (var (start, end) in before.Zip(u.Equipment.Sources))
                if (start.Running && !end.Running && end.FuelMl == 0 && end.EnergyUj == 0)
                    journal.Add(NowUs, "depleted", u.Vehicle,
                        start.FuelMl > 0 ? $"Генератор {start.Id} остался без топлива" : $"Батарея {start.Id} разряжена");
        }
        SettleDrops();
        // Separation sees every body's final pose, regardless of roster order.
        foreach (var u in units)
        {
            if (!u.Mechanics.RequiresStop) continue;
            var others = u.Actuator is { Finished: true, Blocked: false } ? OtherBodies(u) : [];
            if (u.Mechanics.FinishActuator(u.Actuator, u.Pose, others, u.Path.End == u.Path.Start) is { } detail)
                journal.Add(NowUs, "mechanics", u.Vehicle, detail);
        }
        terminals.Advance(elapsed, NowUs);
        transport.Advance(NowUs, delivery.Completed, ReceptionChance);
        foreach (var u in units)
            if (u.Launch.Occupied) Launches.Commit(u, journal, NowUs);
    }

    private void ProcessEvents()
    {
        if (NowUs == cutUs)
            journal.Add(NowUs, "cut", roster[0].Vehicle, "Обратный канал отключён");
        Fields.Expire(NowUs, journal);
        foreach (var u in roster) u.Payload.Recover(NowUs, u.Vehicle, journal);
        foreach (var effect in effects.Where(e => e.DueUs == NowUs))
            DeliverEffect(effect);
        effects.RemoveAll(e => e.DueUs == NowUs);
        ApplyServices();
        ProcessHazards();
        // Keep the incoming velocities through all effects at this instant.
        // A disabled airframe cannot complete a simultaneous landing.
        if (NowUs > 0) ResolveMotion();
        staff.Advance();
        CheckWork();
        ResolveSupport();

        // Finish transfers first. An admission or a sample can consume the last
        // energy, so defer starting another transfer until all charges settle.
        AdvanceLinks(startQueued: false);
        if (NowUs == sampleUs)
        {
            SampleSensors();
            sampleUs += Second;
        }
        if (Cycle.Opened && NowUs == boundaryUs)
        {
            // An earlier group's release can arrive at the exact verdict time.
            // Detach its power and data lines before scoring, without starting
            // queued traffic or committing the open group.
            if (Scenario.EndWhen != null && NowUs < Scenario.DurationUs &&
                units.Any(u => u.Launch.Action == LaunchAction.Release))
            {
                ResolveSupport();
                transport.Settle(delivery.Completed, delivery.Receive);
                CheckWork();
            }
            if (Scenario.Contest != null && NowUs < Scenario.DurationUs) UpdateContest();
            if (EndOnGoal()) return;
            Cycle.ReachBoundary();
            ReleaseGroup();
        }
        else SettleBoundary();
        UpdateCommandIntelligence();
    }

    private void ReleaseGroup()
    {
        CommandRuntimePump?.Invoke();
        if (Cycle.Collect() is not { } group) return;
        Apply(group);
        SettleBoundary();
    }

    private void SettleBoundary()
    {
        AdvanceLinks(startQueued: true);
        if (NowUs == Scenario.DurationUs) Finish();
        else if (Scenario.Contest == null) EndOnGoal();
    }

    private bool EndOnGoal()
    {
        if (Scenario.EndWhen == null || NowUs >= Scenario.DurationUs) return false;
        if (Scenario.Contest == null ? !Reached(sideGoals[Scenario.EndWhen]) : !AttackSucceeded) return false;
        if (Cycle.Opened)
        {
            if (NowUs == boundaryUs)
            {
                // This exit skips SettleBoundary. Resolve power loss and due
                // routes without starting another transmission at the goal.
                transport.Settle(delivery.Completed, delivery.Receive);
                transport.RecheckRoutes();
            }
            foreach (var call in Cycle.Discard())
                journal.Add(NowUs, "call-discarded", call.Id.Actor, "Вызов отменён при досрочном завершении",
                    input: call.Input, decision: new(call.Id.Cycle, call.Id.Attempt, call.Memory, null));
            journal.Add(NowUs, "discard", Scenario.EndWhen, "Незавершённая группа решений отменена");
        }
        Finish();
        return true;
    }

    private void Finish()
    {
        SetResults(Scenario.Goals.Select(Evaluate).ToArray());
        foreach (var result in actualResults) journal.Add(NowUs, "goal", result.Side, result.Reason);
        if (EndedEarly) journal.Add(NowUs, "end", Scenario.EndWhen!, "Досрочное завершение по цели стороны");
        CommandRuntimePump?.Invoke();
    }

    // The checkpoint and research journal retain both actual assessments.
    // A public verdict alone reveals neither the winning vehicle nor the cause.
    private void SetResults(Outcome[] outcomes)
    {
        actualResults = outcomes;
        var visible = PlayerSide == null || outcomes.Length == 0 ? outcomes : [PublicVerdict(PlayerSide)];
        // Only the final scoreboard receives the aggregate. PublicVerdict also
        // feeds actor reports, which must not reveal hidden battle damage.
        if (visible.Length > 0 && Scenario.Budget is { } budget)
        {
            var score = Score(budget.Side);
            visible = [.. visible.Select(o => o.Side == (PlayerSide ?? budget.Side) ? o with { Material = score } : o)];
        }
        Results = Array.AsReadOnly(visible);
    }

    private Outcome PublicVerdict(string side)
    {
        var result = actualResults.Single(r => r.Side == side);
        if (Scenario.Contest != null) return result;
        bool achieved = result.Achieved;
        return new(side, achieved, achieved ? "Условия цели выполнены" : "Причина не установлена");
    }

    private CandidateResult Assess(GoalBrief goal, string vehicle)
    {
        var u = Unit(vehicle);
        if (!u.Present) return new(goal.Side, vehicle, false, false, "Машина вне карты");
        if (u.Pose.Position.DistanceTo(goal.Center) > goal.RadiusM)
            return new(goal.Side, vehicle, true, false, "Машина вне области");
        return new(goal.Side, vehicle, true, true, u.Unavailable(goal.Function, u.Allocate()));
    }

    // Stop at the first success during simulation. Only the final report needs
    // a complete breakdown for all eligible vehicles.
    private bool Reached(GoalBrief goal)
    {
        foreach (string vehicle in goal.Vehicles)
            if (Assess(goal, vehicle).Achieved) return true;
        return false;
    }

    private IEnumerable<CandidateResult> Candidates(Goal goal)
    {
        var brief = sideGoals[goal.Side];
        return ContestVehicles(brief).Select(vehicle => Assess(brief, vehicle));
    }

    private Outcome Evaluate(Goal goal)
    {
        if (Scenario.Contest != null) return ContestResult(goal.Side);
        var candidates = Candidates(goal).ToArray();
        return new(goal.Side, candidates.Any(c => c.Achieved), string.Join(" · ", candidates.Select(c =>
            $"«{c.Vehicle}» — {c.Problem ?? "в области, функция доступна"}")));
    }

    private void Receive(string actor, Reading reading)
    {
        var known = KnowledgeOf(actor);
        // A grant may have been withdrawn during transmission. Never refresh a
        // delayed report from the current holder, only filter the saved values.
        var state = Filter(actor, reading.Self);
        var before = known.Latest(state.Vehicle).Sample;
        if (!known.ReceiveFiltered(state, NowUs)) return;
        controls.Observe(actor, state);
        var change = Scenario.Contest?.Kind is BattleKind.Elimination or BattleKind.Flag ? null :
            GoalEvidence.Change(objectives[actor], before, state, NowUs);
        var result = state.LastResult;
        if (result != null && before?.LastResult?.CommandId == Message.Number(result.CommandId)) result = null;
        string detail = $"Снимок №{state.Sequence}";
        if (change != null) detail += $" · {change.Detail}";
        if (!state.Payload && (change == null || objectives[actor]?.Function != FunctionKind.Payload) &&
            (before?.Payload != false || before.HasPayload != state.HasPayload || before.Charges != state.Charges))
            detail += !state.HasPayload ? " · нагрузка не установлена" : state.Charges == 0 ? " · заряды закончились" : " · нагрузка недоступна";
        if (result != null) detail += $" · №{Message.Number(result.CommandId)} {result.Reason}";
        journal.Add(NowUs, "telemetry", state.Vehicle, detail, result?.CommandId, actor, change: change);
        PublishCommandTelemetry(actor, known.Latest(state.Vehicle).Sample!);
    }

    private void Admit(BattleUnit u, Command command)
    {
        string? reason = controls.Rejection(u, command);
        if (reason == null) reason = OperatorControllerRejection(command);
        if (reason == null && command.Function == FunctionKind.Drive && command.Flight == null && u.Build.Flight != null)
            reason = "Для управления полётом укажите режим и скорость";
        var power = u.Allocate();
        if (u.Unavailable(FunctionKind.Controller, power) != null)
            reason = "Контроллер недоступен";
        if (reason != null)
            u.Result = new(command.Id, false, reason, NowUs, command.Sensor?.Part ?? command.Mechanical?.PartId);
        else if (command.Mechanical is { } operation)
        {
            string? refusal = AdmitMechanical(u, operation);
            string result = operation.Action == MechanicalAction.Cancel ? "Операция отменена" : "Команда механизму принята";
            u.Result = new(command.Id, refusal == null, refusal ?? $"{result} · {operation.PartId}", NowUs, operation.PartId);
        }
        else if (command.Sensor is { } sensor)
        {
            string? refusal = u.SwitchSensor(sensor);
            string result = $"Датчик «{sensor.Part}» {(sensor.Enabled ? "включён" : "выключен")}";
            u.Result = new(command.Id, refusal == null, refusal ?? result, NowUs, sensor.Part);
        }
        else if (command.Remote != null)
            u.Result = terminals.Request(command, NowUs);
        else if (command.Flight is { } order)
        {
            if (order.Launch == LaunchAction.None)
                u.Result = Flight.Admit(u, command, NowUs);
            else
            {
                string? refusal = Launches.Request(u, order, command.Target, Terrain, units);
                string accepted = order.Launch == LaunchAction.Cancel ? "Старт отменён" :
                    order.Launch == LaunchAction.Receive ? "Аппарат принят на носитель" : "Запрос старта принят";
                u.Result = new(command.Id, refusal == null, refusal ?? accepted, NowUs);
            }
        }
        else if (command.Function == FunctionKind.Drive)
            u.Result = u.AdmitGround(command, power, NowUs);
        else if (u.Equipment.SelectPayload(command.Part, command.Load) is not { } option)
            u.Result = new(command.Id, false, "Нагрузка недоступна · укажите устройство и нагрузку", NowUs);
        else if (u.DropBusy(option))
            u.Result = new(command.Id, false, "Сброс занят", NowUs);
        else if (u.DeviceProblem(FunctionKind.Payload, power, option.Part, option) is { } problem)
            u.Result = new(command.Id, false, $"Нагрузка недоступна · {problem}", NowUs);
        else
        {
            var origin = u.World(option.Part);
            u.Result = u.Payload.TryApply(command, NowUs, new(origin.X, origin.Y), Terrain,
                u.Equipment, out var pending, Fields, origin.Z);
            if (pending != null)
            {
                effects.Add(pending);
                if (pending.Profile.Delivery.Mode == DeliveryMode.Timed) PresentRelease(pending);
            }
        }
        if (u.Result.Accepted) RememberOperatorController(command);
        if (command.Function == FunctionKind.Payload && u.Result.Part == null)
            u.Result = u.Result with { Part = command.Part, Load = command.Load };
        journal.Add(NowUs, u.Result.Accepted ? "accepted" : "refused", command.Vehicle,
            command.Remote == null && command.Sensor == null && command.Mechanical == null &&
            command.Ground is not (GroundOrder.Stop or GroundOrder.Off)
                ? Invariant($"№{Message.Number(command.Id)} {u.Result.Reason} · ({command.Target.X:0.0}, {command.Target.Y:0.0})")
                : Invariant($"№{Message.Number(command.Id)} {u.Result.Reason}"), command.Id);
    }
}
