using static System.FormattableString;

namespace Nrtk;

public sealed record Outcome(string Side, bool Achieved, string Reason);
public sealed partial record Machine(string Vehicle, string Side, Pose Pose, long EnergyUj, int Charges,
    bool Drive, bool Camera, bool Payload, double Durability, bool HasBattery = true, bool HasPayload = true,
    double Z = 0, string Skin = "");

public sealed partial class Episode
{
    private const long Second = 1_000_000;
    private const long MaxStepUs = Second / 10;
    private readonly Journal journal = new();
    private readonly EpisodeRandom random;
    private readonly BattleUnit[] units;
    private readonly List<PendingEffect> effects = [];
    private readonly long cutUs;
    private long boundaryUs;
    private long sampleUs;
    private double budgetUs;

    public static Episode Load(string catalogJson, string scenarioJson, long? cutReturnUs = null) =>
        new(Scenario.Read<Catalog>(catalogJson), Scenario.Read<Scenario>(scenarioJson), cutReturnUs);

    private Episode(Catalog catalog, Scenario scenario, long? cutReturnUs, SavedBattle? saved = null)
    {
        Scenario = scenario;
        Terrain = new(scenario.Map);
        var builds = scenario.Resolve(catalog, Terrain);
        Fields = new(scenario.Sites, Terrain, scenario.DurationUs);
        units = scenario.Actors.Select((actor, i) => new BattleUnit(actor,
            scenario.Vehicles.Single(v => v.Vehicle == actor.Vehicle), builds[i], Terrain, journal)).ToArray();
        var loose = units.SelectMany(u => u.Mechanics.LooseBodies).ToArray();
        if (loose.Any(body => !Terrain.CanStand(body, Fields.Obstacles)) ||
            units.Any(u => !GroundMotion.CanStand(u.Pose, Terrain, u.Design,
                [.. loose, .. Fields.Obstacles, .. units.Where(v => v != u).SelectMany(v => v.Bodies())])))
            throw new InvalidDataException("Проверьте размещение машин и свободных частей на старте.");

        if (cutReturnUs < 0)
            throw new ArgumentOutOfRangeException(nameof(cutReturnUs));
        cutUs = cutReturnUs ?? long.MaxValue;
        if (saved != null)
        {
            random = new EpisodeRandom(saved.Random);
            Restore(saved);
            return;
        }
        random = new EpisodeRandom(scenario.Seed);
        journal.Add(0, "start", Terrain.MapId, $"Начало боя · генератор {scenario.Seed}");
        ProcessEvents();
    }

    public Scenario Scenario { get; }
    public Terrain Terrain { get; }
    public FieldEffects Fields { get; }
    public IReadOnlyList<Machine> Machines => units.Select(u => u.Inspect()).ToArray();
    public IReadOnlyList<Entry> Events => journal.Entries;
    public ActorView View(string actor) => units.Single(u => u.Actor.Actor == actor).Knowledge.View(NowUs);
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

    public Obstacle[] Footprint(string vehicle) => units.Single(u => u.Actor.Vehicle == vehicle).Bodies();
    public Obstacle[] Loose(string vehicle) => [.. units.Single(u => u.Actor.Vehicle == vehicle).Mechanics.LooseBodies];

    private BattleUnit NearestOpponent(BattleUnit u) => units.Where(v => v.Actor.Side != u.Actor.Side)
        .MinBy(v => v.Pose.Position.DistanceTo(u.Pose.Position))!;
    private Obstacle[] OtherBodies(BattleUnit u) =>
        [.. Fields.Obstacles, .. units.Where(v => v != u).SelectMany(v => v.Bodies().Concat(v.Mechanics.LooseBodies))];

    private Obstacle[] Obstacles() => [.. Fields.Obstacles, .. units.SelectMany(u => u.Mechanics.LooseBodies)];

    private long PlanStep()
    {
        long next = Math.Min(Scenario.DurationUs, Math.Min(NextBoundaryUs, sampleUs));
        next = Math.Min(next, Fields.NextUs);
        if (cutUs > NowUs) next = Math.Min(next, cutUs);
        foreach (var effect in effects) next = Math.Min(next, effect.DueUs);
        var obstacles = Obstacles();
        foreach (var u in units)
        {
            next = Math.Min(next, Math.Min(u.Link.NextUs, u.Payload.NextUs));
            u.Power = u.Allocate();
            u.Others = u.Mechanics.Capture().Active == null ? [] : OtherBodies(u);
        }
        long elapsed = Math.Min(next - NowUs, MaxStepUs);

        // A turn, terrain change or battery cutoff on either machine shortens the
        // common step. Recalculate both actual draws for that shorter segment.
        long proposed;
        do
        {
            proposed = elapsed;
            foreach (var u in units)
            {
                var target = u.Mechanics.RequiresStop || u.Unavailable(FunctionKind.Drive, u.Power) != null
                    ? null : u.Target;
                u.Motion = GroundMotion.Propose(u.Pose, target, Terrain, u.Build.Drive,
                    u.Power.DriveWatts, elapsed, u.Design, obstacles);
                u.Path = GroundMotion.Path(u.Position, u.Motion, Terrain);
                u.Watts = u.Motion.Watts;
                elapsed = u.Power.LimitInterval(u.Path.IntervalUs, u.Watts);
                elapsed = u.Mechanics.LimitInterval(elapsed, u.Pose, u.Power.HasPower, u.Others);
            }
            if (elapsed == proposed) elapsed = LimitHazards(elapsed);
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
                foreach (var u in units) u.Input = u.Knowledge.View(NowUs);
                foreach (var u in units) u.Decision = Operators.Decide(u.Actor, u.Input!);
            }
        }
        NowUs += elapsed;
        foreach (var u in units)
        {
            var before = u.Equipment.Sources;
            u.Power.Consume(elapsed, u.Watts);
            if (u.Mechanics.Advance(elapsed, u.Pose, u.Power.HasPower, u.Others) is { } detail)
                journal.Add(NowUs, "mechanics", u.Actor.Vehicle, detail);
            u.Position = u.Path.End;
            u.Velocity = u.Path.After;
            foreach (var (start, end) in before.Zip(u.Equipment.Sources))
                if (start.Running && !end.Running && end.FuelMl == 0 && end.EnergyUj == 0)
                    journal.Add(NowUs, "depleted", u.Actor.Vehicle,
                        start.FuelMl > 0 ? $"Генератор {start.Id} остался без топлива" : $"Батарея {start.Id} разряжена");
            if (u.Motion.Reached || u.Motion.Blocked)
            {
                u.Target = null;
                journal.Add(NowUs, "stop", u.Actor.Vehicle, u.Motion.Reached ? "Цель достигнута" : "Препятствие");
            }
        }
    }

    private void ProcessEvents()
    {
        if (NowUs == cutUs)
            journal.Add(NowUs, "cut", units[0].Actor.Vehicle, "Обратный канал отключён");
        Fields.Expire(NowUs, journal);
        foreach (var u in units) u.Payload.Recover(NowUs, u.Actor.Vehicle, journal);
        foreach (var effect in effects.Where(e => e.DueUs == NowUs))
            effect.Resolve(units.Select(u => new ImpactTarget(u.Actor.Vehicle, u.Design,
                u.World, u.Payload)), Terrain, random, journal, Fields);
        effects.RemoveAll(e => e.DueUs == NowUs);
        ProcessFields();

        // Finish transfers first. An admission or a sample can consume the last
        // energy, so defer starting another transfer until all charges settle.
        AdvanceLinks(startQueued: false);
        if (NowUs == sampleUs)
        {
            foreach (var u in units)
            {
                var power = u.Allocate();
                var problem = u.Unavailable(FunctionKind.Controller, power);
                if (problem != u.SampleProblem)
                {
                    u.SampleProblem = problem;
                    if (problem != null)
                        journal.Add(NowUs, "sample.missed", u.Actor.Vehicle, $"Нет снимка · контроллер · {problem}");
                }
                if (problem != null) continue;
                string? unavailable = u.Unavailable(FunctionKind.Camera, power);
                Transform3? aperture = unavailable == null
                    ? u.World(u.Design.Owner(FunctionKind.Camera)!.Id) : null;
                var reading = Camera.Sample(u.Actor.Vehicle, NowUs / Second + 1, NowUs, u.Pose,
                    NearestOpponent(u).Pose.Position, u.Build.Camera, u.Equipment, u.Result, Terrain, random,
                    aperture, unavailable == null);
                var state = u.Inspect();
                reading = reading with { Self = reading.Self with
                {
                    Drive = state.Drive, Camera = state.Camera, Payload = state.Payload,
                    HasBattery = state.HasBattery, HasPayload = state.HasPayload, Charges = state.HasPayload ? state.Charges : 0
                } };
                string result = unavailable ?? (reading.Contact == null ? "отметки нет" : "отметка есть");
                journal.Add(NowUs, "sample", u.Actor.Vehicle,
                    Invariant($"Снимок №{reading.Self.Sequence} · сигнал {reading.Raw:0.###} · {result}"));
                if (u.Actor.Local) Receive(u, reading);
                else u.Link.Send(reading);
            }
            sampleUs += Second;
        }
        if (NowUs == boundaryUs && NowUs != 0)
            foreach (var u in units) Apply(u);
        AdvanceLinks(startQueued: true);
        CheckWork();

        if (Finished)
            Results = Scenario.Goals.Select(Evaluate).ToArray();
    }

    private Outcome Evaluate(Goal goal)
    {
        string reason = "Машина вне области";
        bool achieved = false;
        foreach (var u in units)
        {
            if (u.Actor.Side != goal.Side || goal.Vehicles?.Contains(u.Actor.Vehicle) == false ||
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

    private void AdvanceLinks(bool startQueued)
    {
        foreach (var u in units)
        {
            var rates = u.RadioRates();
            u.Link.Advance(NowUs, rates.Command > 0 || rates.Reading > 0, u != units[0] || NowUs < cutUs,
                command => Admit(u, command), reading => Receive(u, reading), startQueued, rates.Command, rates.Reading);
        }
    }

    private void Receive(BattleUnit u, Reading reading)
    {
        if (!u.Knowledge.Receive(reading, NowUs)) return;
        var state = reading.Self;
        string contact = reading.Contact is { } c
            ? Invariant($" · отметка ({c.Estimate.X:0.0}, {c.Estimate.Y:0.0}) ±{c.ErrorM:0.0} м") : "";
        string receipt = state.LastResult is { } result ? $" · №{result.CommandId} {result.Reason}" : "";
        if (!state.Payload)
            receipt += !state.HasPayload ? " · нагрузка не установлена" : state.Charges == 0 ? " · заряды закончились" : " · нагрузка недоступна";
        journal.Add(NowUs, "telemetry", u.Actor.Vehicle, $"Снимок №{state.Sequence}{contact}{receipt}",
            state.LastResult?.CommandId, u.Actor.Actor);
    }

    private void Apply(BattleUnit u)
    {
        var decision = u.Decision!;
        var input = u.Input!;
        u.Input = null;
        u.Decision = null;
        var actor = u.Actor;
        Command? command = decision.Request is { } request
            ? new Command(++u.RequestCount, actor.Actor, actor.Vehicle, request.Function,
                request.Target, NowUs, NowUs + Scenario.CommandLifetimeUs) { TargetZ = request.TargetZ }
            : null;
        string reference = input.Self == null ? "без данных" : $"снимок №{input.Self.Sequence}";
        if (input.Contact is { } mark) reference += Invariant($" · отметка {mark.SampleUs / 1e6:0.###} с");
        string action = command == null ? "" : $"№{command.Id} ";
        journal.Add(NowUs, "decision", actor.Actor, $"{action}{decision.Reason} · {reference}",
            command?.Id, actor.Actor, input, command);
        if (command == null) return;
        if (actor.Local) u.Link.Local(command, c => Admit(u, c));
        else u.Link.Send(command);
    }

    private void Admit(BattleUnit u, Command command)
    {
        string? reason = Operators.Rejection(u.Actor, command, NowUs);
        var power = u.Allocate();
        if (u.Unavailable(FunctionKind.Controller, power) != null)
            reason = "Контроллер недоступен";
        if (reason != null)
            u.Result = new(command.Id, false, reason, NowUs);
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
            Invariant($"№{command.Id} {u.Result.Reason} · ({command.Target.X:0.0}, {command.Target.Y:0.0})"), command.Id);
    }
}
