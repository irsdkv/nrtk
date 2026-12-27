using static System.FormattableString;

namespace Nrtk;

public sealed record Outcome(string Side, bool Achieved, string Reason);
public sealed partial record Machine(string Vehicle, string Side, Pose Pose, long EnergyUj, int Charges,
    bool Drive, bool Camera, bool Payload, double Durability, bool HasBattery = true, bool HasPayload = true,
    double Z = 0, string Skin = "", bool Wing = false);

public sealed partial class Episode : IDisposable
{
    private const long Second = 1_000_000;
    private const long MaxStepUs = Second / 10;
    private readonly Journal journal;
    private readonly EpisodeRandom random;
    private readonly BattleUnit[] units;
    private readonly Dictionary<string, BattleUnit> machines;
    private readonly Dictionary<string, ActorProfile> actors;
    private readonly Dictionary<string, Knowledge> knowledge;
    private (ActorView Input, Decision Decision)[] pending = [];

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
        new(Scenario.Read<Catalog>(catalogJson), Scenario.Read<Scenario>(scenarioJson), cutReturnUs);

    private Episode(Catalog catalog, Scenario scenario, long? cutReturnUs, SavedBattle? saved = null, Journal? history = null)
    {
        journal = history ?? new();
        Scenario = scenario;
        Terrain = new(scenario.Map);
        var builds = scenario.Resolve(catalog, Terrain);
        Fields = new(scenario.Sites, Terrain, scenario.DurationUs);
        units = scenario.Vehicles.Select((v, i) => new BattleUnit(scenario.SideOf(v.Vehicle), v, builds[i], Terrain)).ToArray();
        machines = units.ToDictionary(u => u.Vehicle);
        actors = scenario.Actors.ToDictionary(a => a.Actor);
        knowledge = scenario.Actors.ToDictionary(a => a.Actor, a => new Knowledge(a));
        PlaceUnits();

        if (cutReturnUs < 0)
            throw new ArgumentOutOfRangeException(nameof(cutReturnUs));
        cutUs = cutReturnUs ?? long.MaxValue;
        random = saved == null ? new EpisodeRandom(scenario.Seed) : new EpisodeRandom(saved.Random);
        nodes = scenario.Terminals.Length == 0 ? Terminals.Defaults(units, scenario.Actors) : scenario.Terminals;
        terminals = new(nodes, units, Terrain, journal, OtherBodies);
        transport = CreateTransport();
        foreach (var u in units)
            if (u.Build.RemoteNodes != null) u.RemoteProblem = terminals.RadioProblem;
        delivery = new(scenario, transport, journal, () => NowUs, terminals.Resolve, Deliver,
            (message, _, result) => board!.Reply(message, result));
        board = new(scenario, journal, delivery);
        if (saved != null)
        {
            Restore(saved);
            return;
        }
        journal.Add(0, "start", Terrain.MapId, $"Начало боя · генератор {scenario.Seed}");
        ProcessEvents();
    }

    public void Dispose() => journal.Dispose();

    public Scenario Scenario { get; }
    public string? PlayerSide => Scenario.PlayerSide;
    public Terrain Terrain { get; }
    public FieldEffects Fields { get; }
    public IReadOnlyList<Machine> Machines => units.Select(u => u.Inspect()).ToArray();
    public IReadOnlyList<Entry> Events => journal.Entries;
    public IReadOnlyList<Entry> EventsFor(string actor) => journal.For(actor);
    public IReadOnlyList<Outcome> Results { get; private set; } = [];
    public long NowUs { get; private set; }
    public bool Finished => NowUs == Scenario.DurationUs;
    public bool CanSave => Finished || NowUs == boundaryUs;
    public bool Paused { get; set; }
    public double Speed { get; set; } = 1;

    // Rendering contributes a budget. Neither a short frame nor a pause splits a model step.
    public void Advance(double realSeconds, bool stopForSave = false)
    {
        if (Paused || Finished || stopForSave && CanSave) return;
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
            if (stopForSave && CanSave)
            {
                budgetUs = 0;
                break;
            }
        }
    }

    public void RunToEnd()
    {
        if (Paused) return;
        while (!Finished)
        {
            Move(PlanStep());
            ProcessEvents();
        }
    }

    private long NextBoundaryUs => NowUs != boundaryUs ? boundaryUs :
        Scenario.DurationUs - NowUs < Scenario.IntervalUs ? long.MaxValue : NowUs + Scenario.IntervalUs;

    public Obstacle[] Footprint(string vehicle) => Unit(vehicle).Bodies();
    public Obstacle[] Loose(string vehicle) => [.. Unit(vehicle).Mechanics.LooseBodies];

    private Obstacle[] OtherBodies(BattleUnit u) =>
        [.. Fields.Obstacles, .. units.Where(v => v != u).SelectMany(v => v.Bodies().Concat(v.Mechanics.LooseBodies))];

    private Obstacle[] Obstacles() => [.. Fields.Obstacles, .. units.SelectMany(u => u.Mechanics.LooseBodies)];

    private long PlanStep()
    {
        long next = Math.Min(Scenario.DurationUs, Math.Min(NextBoundaryUs, sampleUs));
        next = Math.Min(next, Math.Min(Fields.NextUs, NextLinkEvent()));
        if (cutUs > NowUs) next = Math.Min(next, cutUs);
        foreach (var effect in effects) next = Math.Min(next, effect.DueUs);
        var obstacles = Obstacles();
        foreach (var u in units)
        {
            next = Math.Min(next, u.Payload.NextUs);
            u.Power = u.Allocate();
            u.Others = u.Mechanics.Capture().Active == null ? [] : OtherBodies(u);
        }
        long elapsed = terminals.LimitInterval(Math.Min(next - NowUs, MaxStepUs));

        // A turn, terrain change or battery cutoff on either machine shortens the
        // common step. Recalculate both actual draws for that shorter segment.
        long proposed;
        do
        {
            proposed = elapsed;
            elapsed = ProposeMotion(proposed, obstacles);
        } while (elapsed < proposed);
        return elapsed;
    }

    private void Move(long elapsed)
    {
        // Freeze inputs only when the first segment actually starts. A short
        // frame, save or pause at the boundary must not open a decision.
        if (NowUs == boundaryUs)
        {
            boundaryUs = NextBoundaryUs;
            if (boundaryUs != long.MaxValue)
            {
                var inputs = Scenario.Actors.Select(a => View(a.Actor)).ToArray();
                pending = inputs.Select(input => (input, Operators.Decide(Actor(input.Actor), input))).ToArray();
            }
        }
        ObserveRadio(nodes.Where(n => transport.Emitting(n.Id)).Select(n => terminals.Endpoint(n.Id)));
        NowUs += elapsed;
        foreach (var u in units)
        {
            var before = u.Equipment.Sources;
            u.Power.Consume(elapsed, u.Watts);
            if (u.Mechanics.Advance(elapsed, u.Pose, u.Power.HasPower, u.Others) is { } detail)
                journal.Add(NowUs, "mechanics", u.Vehicle, detail);
            u.Position = u.Path.End;
            u.Velocity = u.Path.After;
            foreach (var (start, end) in before.Zip(u.Equipment.Sources))
                if (start.Running && !end.Running && end.FuelMl == 0 && end.EnergyUj == 0)
                    journal.Add(NowUs, "depleted", u.Vehicle,
                        start.FuelMl > 0 ? $"Генератор {start.Id} остался без топлива" : $"Батарея {start.Id} разряжена");
        }
        terminals.Advance(elapsed, NowUs);
        transport.Advance(NowUs, delivery.Completed, ReceptionChance);
        foreach (var u in units)
            if (u.Launch.Occupied) Launches.Commit(u, journal, NowUs);
    }

    private void ProcessEvents()
    {
        if (NowUs == cutUs)
            journal.Add(NowUs, "cut", units[0].Vehicle, "Обратный канал отключён");
        Fields.Expire(NowUs, journal);
        foreach (var u in units) u.Payload.Recover(NowUs, u.Vehicle, journal);
        foreach (var effect in effects.Where(e => e.DueUs == NowUs))
            effect.Resolve(units.Select(u => new ImpactTarget(u.Vehicle, u.Design,
                u.World, u.Payload)), Terrain, random, journal, Fields);
        effects.RemoveAll(e => e.DueUs == NowUs);
        ProcessHazards();
        // Keep the incoming velocities through all effects at this instant.
        // A disabled airframe cannot complete a simultaneous landing.
        if (NowUs > 0) ResolveMotion();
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
        if (NowUs == boundaryUs && NowUs != 0)
            foreach (var (input, decision) in pending) Apply(input, decision);
        AdvanceLinks(startQueued: true);

        if (Finished)
            Results = Scenario.Goals.Select(Evaluate).ToArray();
    }

    private Outcome Evaluate(Goal goal)
    {
        string reason = "Машина вне области";
        bool achieved = false;
        foreach (var u in units)
        {
            if (u.Side != goal.Side || goal.Vehicles?.Contains(u.Vehicle) == false ||
                u.Pose.Position.DistanceTo(goal.Center) > goal.RadiusM) continue;
            if (u.Unavailable(goal.Function, u.Allocate()) is not { } problem)
            {
                achieved = true;
                reason = "Машина в области, функция доступна";
                break;
            }
            reason = goal.Function == FunctionKind.Payload && u.HasPayload && u.Payload.Durability == 0
                ? "Нагрузка повреждена" : problem;
        }
        journal.Add(NowUs, "goal", goal.Side, reason);
        return new(goal.Side, achieved, reason);
    }

    private void Receive(string actor, Reading reading)
    {
        var owner = Actor(actor);
        var known = KnowledgeOf(actor);
        if (!known.Receive(reading, NowUs, owner.Interpretation, random)) return;
        var state = reading.Self;
        if (state.Vehicle != owner.Vehicle)
        {
            journal.Add(NowUs, "telemetry", state.Vehicle, $"Снимок №{state.Sequence}", audience: actor);
            return;
        }
        var delivered = known.View(NowUs);
        string contact = delivered.ContactReceivedUs == NowUs && delivered.Contact is { } c
            ? Invariant($" · отметка ({c.Estimate.X:0.0}, {c.Estimate.Y:0.0}) ±{c.ErrorM:0.0} м") : "";
        string receipt = state.LastResult is { } result ? $" · №{Message.Number(result.CommandId)} {result.Reason}" : "";
        if (!state.Payload)
            receipt += !state.HasPayload ? " · нагрузка не установлена" : state.Charges == 0 ? " · заряды закончились" : " · нагрузка недоступна";
        journal.Add(NowUs, "telemetry", owner.Vehicle, $"Снимок №{state.Sequence}{contact}{receipt}",
            state.LastResult?.CommandId, actor);
    }

    private void Apply(ActorView input, Decision decision)
    {
        var actor = Actor(input.Actor);
        Command? command = decision.Request is { } request
            ? Issue(actor, input, request)
            : null;
        string reference = input.Self == null ? "без данных" : $"снимок №{input.Self.Sequence}";
        if (input.Contact is { } mark) reference += Invariant($" · отметка {mark.SampleUs / 1e6:0.###} с");
        string action = command == null ? "" : $"№{Message.Number(command.Id)} ";
        journal.Add(NowUs, "decision", actor.Actor, $"{action}{decision.Reason} · {reference}",
            command?.Id, actor.Actor, input, command);
        if (command != null) SendCommand(Unit(command.Vehicle), command);
        if (decision.Briefing is { } note)
        {
            delivery.SendMail(actor.Actor, note.Address, note.Text, confirm: true);
            if (note.Scope != null)
                board.Edit(actor.Actor, new(note.Scope, actor.Vehicle, 0, actor.Destination, note.Text, input.NowUs, 0), NowUs);
        }
    }

    private void Admit(BattleUnit u, Command command)
    {
        string? reason = Operators.Rejection(Actor(command.Actor), command, NowUs);
        if (reason == null && (u.Control.For(command.Function) is not { Active: true } assignment ||
            assignment.Number != command.Assignment))
            reason = "Назначение управления недействительно";
        var power = u.Allocate();
        if (u.Unavailable(FunctionKind.Controller, power) != null)
            reason = "Контроллер недоступен";
        if (reason != null)
            u.Result = new(command.Id, false, reason, NowUs);
        else if (command.Remote != null)
            u.Result = terminals.Request(command, NowUs);
        else if (command.Flight is { } order)
        {
            if (order.Launch == LaunchAction.None)
                u.Result = Flight.Admit(u, command, NowUs);
            else
            {
                string? refusal = Launches.Request(u, order, command.Target, Terrain);
                string accepted = order.Launch == LaunchAction.Cancel ? "Старт отменён" : "Запрос старта принят";
                u.Result = new(command.Id, refusal == null, refusal ?? accepted, NowUs);
            }
        }
        else if (command.Function == FunctionKind.Drive)
        {
            bool allowed = u.Unavailable(FunctionKind.Drive, power) == null;
            if (allowed) u.Target = command.Target == u.Pose.Position ? null : command.Target;
            u.Result = new(command.Id, allowed, allowed ? "Движение принято" : "Привод недоступен", NowUs);
        }
        else if (u.Unavailable(FunctionKind.Payload, power) is { } problem)
            u.Result = new(command.Id, false, $"Нагрузка недоступна · {problem}", NowUs);
        else
        {
            var origin = u.World(u.Design.Owner(FunctionKind.Payload)!.Id);
            u.Result = u.Payload.TryApply(command, NowUs, new(origin.X, origin.Y), Terrain,
                u.Equipment, out var pending, Fields, origin.Z);
            if (pending != null) effects.Add(pending);
        }
        journal.Add(NowUs, u.Result.Accepted ? "accepted" : "refused", command.Vehicle,
            Invariant($"№{Message.Number(command.Id)} {u.Result.Reason} · ({command.Target.X:0.0}, {command.Target.Y:0.0})"), command.Id);
    }
}
