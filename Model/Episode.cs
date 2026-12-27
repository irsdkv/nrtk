using static System.FormattableString;

namespace Nrtk;

public sealed record Outcome(string Side, bool Achieved, string Reason);
public sealed record Machine(string Vehicle, string Side, Pose Pose, long EnergyUj, int Charges,
    bool Drive, bool Camera, bool Payload, double Durability);

public sealed class Episode
{
    private const long Second = 1_000_000;
    private const long MaxStepUs = Second / 10;
    private readonly Journal journal = new();
    private readonly EpisodeRandom random;
    private readonly Unit[] units;
    private readonly List<PendingEffect> effects = [];
    private readonly long cutUs;
    private long boundaryUs;
    private long sampleUs;
    private double budgetUs;

    private sealed class Unit(ActorProfile actor, Placement start, Build build, Journal journal)
    {
        public readonly ActorProfile Actor = actor;
        public readonly Build Build = build;
        public readonly Equipment Equipment = new(build.Assembly);
        public readonly Payload Payload = new(build.Effect);
        public readonly VehicleLink Link = new(actor.Actor, actor.Vehicle, build.Radio, journal);
        public readonly Knowledge Knowledge = new(actor.Actor, actor.Vehicle);
        public Pose Pose = start.Start;
        public Point? Target;
        public ActionResult? Result;
        public GroundStep Motion;
        public long RequestCount;
        public ActorView? Input;
        public Decision? Decision;

        public int RadioWatts => Equipment.RadioWatts(Link.Transmitting);
        public double DriveWatts => Math.Min(Build.Drive.MaxWatts, Equipment.DriveLimitWatts(RadioWatts));
        public bool CanMove => DriveWatts > Build.Drive.IdleWatts;

        public Machine Inspect() => new(Actor.Vehicle, Actor.Side, Pose, Equipment.EnergyUj, Equipment.Charges,
            CanMove, Equipment.Available(FunctionKind.Camera),
            Equipment.Available(FunctionKind.Payload), Payload.Durability);
    }

    public static Episode Load(string catalogJson, string scenarioJson, long? cutReturnUs = null) =>
        new(Scenario.Read<Catalog>(catalogJson), Scenario.Read<Scenario>(scenarioJson), cutReturnUs);

    private Episode(Catalog catalog, Scenario scenario, long? cutReturnUs)
    {
        Scenario = scenario;
        var builds = scenario.Resolve(catalog, Terrain);
        units = scenario.Actors.Select((actor, i) => new Unit(actor,
            scenario.Vehicles.Single(v => v.Vehicle == actor.Vehicle), builds[i], journal)).ToArray();
        if (units[0].Pose.Position.DistanceTo(units[1].Pose.Position) <
            builds[0].Drive.RadiusM + builds[1].Drive.RadiusM)
            throw new InvalidDataException("Машины пересекаются на старте.");

        if (cutReturnUs < 0)
            throw new ArgumentOutOfRangeException(nameof(cutReturnUs));
        cutUs = cutReturnUs ?? long.MaxValue;
        random = new EpisodeRandom(scenario.Seed);
        journal.Add(0, "start", Terrain.Id, $"Начало боя · генератор {scenario.Seed}");
        ProcessEvents();
    }

    public Scenario Scenario { get; }
    public Terrain Terrain { get; } = new();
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

    private long PlanStep()
    {
        long next = Math.Min(Scenario.DurationUs, Math.Min(NextBoundaryUs, sampleUs));
        if (cutUs > NowUs) next = Math.Min(next, cutUs);
        foreach (var effect in effects) next = Math.Min(next, effect.DueUs);
        foreach (var u in units) next = Math.Min(next, u.Link.NextUs);
        long elapsed = Math.Min(next - NowUs, MaxStepUs);

        // A turn, terrain change or battery cutoff on either machine shortens the
        // common step. Recalculate both actual draws for that shorter segment.
        long proposed;
        do
        {
            proposed = elapsed;
            foreach (var u in units)
            {
                u.Motion = GroundMotion.Propose(u.Pose, u.Target, Terrain, u.Build.Drive,
                    u.DriveWatts, elapsed);
                elapsed = u.Equipment.LimitInterval(u.Motion.IntervalUs, u.RadioWatts + u.Motion.Watts);
            }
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
            bool powered = u.Equipment.Available(FunctionKind.Controller);
            u.Equipment.Consume(elapsed, u.RadioWatts + u.Motion.Watts);
            u.Pose = u.Motion.Pose;
            if (powered && !u.Equipment.Available(FunctionKind.Controller))
                journal.Add(NowUs, "depleted", u.Actor.Vehicle, "Батарея разряжена");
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
        foreach (var effect in effects.Where(e => e.DueUs == NowUs))
            effect.Resolve(units.Select(u => new ImpactTarget(u.Actor.Vehicle, u.Pose.Position,
                u.Build.Drive.RadiusM, u.Payload, u.Equipment)), Terrain, random, journal);
        effects.RemoveAll(e => e.DueUs == NowUs);

        // Finish transfers first. An admission or a sample can consume the last
        // energy, so defer starting another transfer until all charges settle.
        AdvanceLinks(startQueued: false);
        if (NowUs == sampleUs)
        {
            foreach (var u in units)
            {
                if (!u.Equipment.Available(FunctionKind.Controller)) continue;
                var other = u == units[0] ? units[1] : units[0];
                var reading = Camera.Sample(u.Actor.Vehicle, NowUs / Second + 1, NowUs, u.Pose,
                    other.Pose.Position, u.Build.Camera, u.Equipment, u.Result, Terrain, random);
                if (reading.Self.Drive != u.CanMove)
                    reading = reading with { Self = reading.Self with { Drive = u.CanMove } };
                journal.Add(NowUs, "sample", u.Actor.Vehicle,
                    Invariant($"Снимок №{reading.Self.Sequence} · сигнал {reading.Raw:0.###} · отметка {(reading.Contact == null ? "нет" : "есть")}"));
                if (u.Actor.Local) Receive(u, reading);
                else u.Link.Send(reading);
            }
            sampleUs += Second;
        }
        if (NowUs == boundaryUs && NowUs != 0)
            foreach (var u in units) Apply(u);
        AdvanceLinks(startQueued: true);

        if (Finished)
        {
            Results = units.Select(u =>
            {
                var goal = Scenario.Goals.Single(g => g.Side == u.Actor.Side);
                bool inside = u.Pose.Position.DistanceTo(goal.Center) <= goal.RadiusM;
                bool achieved = inside && (goal.Function == FunctionKind.Drive
                    ? u.CanMove : u.Equipment.Available(goal.Function));
                string reason = !inside ? "Машина вне области" :
                    achieved ? "Машина в области, функция доступна" :
                    goal.Function == FunctionKind.Payload && u.Payload.Durability == 0 ? "Нагрузка повреждена" :
                    goal.Function == FunctionKind.Payload && u.Equipment.Charges == 0 ? "Заряды закончились" :
                    goal.Function == FunctionKind.Drive && u.Equipment.EnergyUj > 0 ? "Не хватает мощности" :
                    "Недостаточно энергии";
                journal.Add(NowUs, "goal", goal.Side, reason);
                return new Outcome(goal.Side, achieved, reason);
            }).ToArray();
        }
    }

    private void AdvanceLinks(bool startQueued)
    {
        foreach (var u in units)
            u.Link.Advance(NowUs, u.Equipment.Available(FunctionKind.Radio), u != units[0] || NowUs < cutUs,
                command => Admit(u, command), reading => Receive(u, reading), startQueued);
    }

    private void Receive(Unit u, Reading reading)
    {
        if (!u.Knowledge.Receive(reading, NowUs)) return;
        var state = reading.Self;
        string contact = reading.Contact is { } c
            ? Invariant($" · отметка ({c.Estimate.X:0.0}, {c.Estimate.Y:0.0}) ±{c.ErrorM:0.0} м") : "";
        string receipt = state.LastResult is { } result ? $" · №{result.CommandId} {result.Reason}" : "";
        if (!state.Payload)
            receipt += state.Charges == 0 ? " · заряды закончились" : " · нагрузка недоступна";
        journal.Add(NowUs, "telemetry", u.Actor.Vehicle, $"Снимок №{state.Sequence}{contact}{receipt}",
            state.LastResult?.CommandId, u.Actor.Actor);
    }

    private void Apply(Unit u)
    {
        var decision = u.Decision!;
        var input = u.Input!;
        u.Input = null;
        u.Decision = null;
        var actor = u.Actor;
        Command? command = decision.Request is { } request
            ? new Command(++u.RequestCount, actor.Actor, actor.Vehicle, request.Function,
                request.Target, NowUs, NowUs + Scenario.CommandLifetimeUs)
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

    private void Admit(Unit u, Command command)
    {
        string? reason = Operators.Rejection(u.Actor, command, NowUs);
        if (!u.Equipment.Available(FunctionKind.Controller))
            reason = "Контроллер недоступен";
        if (reason != null)
            u.Result = new(command.Id, false, reason, NowUs);
        else if (command.Function == FunctionKind.Drive)
        {
            bool allowed = u.CanMove;
            if (allowed) u.Target = command.Target == u.Pose.Position ? null : command.Target;
            u.Result = new(command.Id, allowed, allowed ? "Движение принято" : "Привод недоступен", NowUs);
        }
        else
        {
            u.Result = u.Payload.TryApply(command, NowUs, u.Pose.Position, Terrain, u.Equipment, out var pending);
            if (pending != null) effects.Add(pending);
        }
        journal.Add(NowUs, u.Result.Accepted ? "accepted" : "refused", command.Vehicle,
            Invariant($"№{command.Id} {u.Result.Reason} · ({command.Target.X:0.0}, {command.Target.Y:0.0})"), command.Id);
    }
}
