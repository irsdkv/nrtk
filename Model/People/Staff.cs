namespace Nrtk;

internal sealed partial class Staff
{
    private readonly Scenario scenario;
    private readonly Journal journal;
    private readonly Func<long> now;
    private readonly Dictionary<string, Person> people;

    // Only a change in activity commits a time segment. Reading and saving
    // leave the start of that segment intact, even after a long pause.
    private sealed class Person(PersonProfile profile)
    {
        public readonly PersonProfile Profile = profile;
        public PersonState Data = new(profile.Id, profile.Side, profile.Vehicle, Duty.Waiting,
            profile.Fatigue, profile.SleepDebt, 0, 0, 0, 0, 0, null, null);
        public long SinceUs;
        public int Duties;
        public RestPeriod? Rest;

        public Duty Current(long at) => Data.LostUs != null ? Duty.Lost
            : Rest != null && Rest.StartUs <= at ? Rest.Sleep ? Duty.Sleeping : Duty.Break
            : Duties > 0 || Data.Job != null ? Duty.Working : Duty.Waiting;

        public (double Fatigue, double Debt) Load(long at)
        {
            double hours = (at - SinceUs) / 3_600_000_000d;
            double rate = Data.Duty switch { Duty.Working => .1, Duty.Break => -.2, Duty.Sleeping => -.25, _ => 0 };
            return (Math.Clamp(Data.Fatigue + hours * rate, 0, 1),
                Math.Clamp(Data.SleepDebt + hours * (Data.Duty == Duty.Sleeping ? -.125 : .025), 0, 1));
        }

        public PersonState At(long at)
        {
            if (Data.Duty == Duty.Lost || at == SinceUs) return Data;
            long elapsed = at - SinceUs;
            var (fatigue, debt) = Load(at);
            var state = Data with { Fatigue = fatigue, SleepDebt = debt };
            return state.Duty switch
            {
                Duty.Working when state.Vehicle != null => state with { OnMapWorkUs = state.OnMapWorkUs + elapsed },
                Duty.Working => state with { OffMapWorkUs = state.OffMapWorkUs + elapsed },
                Duty.Break => state with { BreakUs = state.BreakUs + elapsed },
                Duty.Sleeping => state with { SleepUs = state.SleepUs + elapsed },
                _ => state with { WaitUs = state.WaitUs + elapsed }
            };
        }
    }

    public static void Validate(Scenario s, FunctionProfile[] functions)
    {
        var actors = s.Actors.ToDictionary(a => a.Actor);
        HashSet<string> ids = [];
        foreach (var p in s.People)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.Id) || !ids.Add(p.Id) ||
                !s.Goals.Any(g => g.Side == p.Side) ||
                actors.TryGetValue(p.Id, out var actor) && (!actor.Human || actor.Side != p.Side) ||
                p.Vehicle != null && !s.Vehicles.Any(v => v.Vehicle == p.Vehicle && s.SideOf(v.Vehicle) == p.Side) ||
                p.Fatigue is not (>= 0 and <= 1) || p.SleepDebt is not (>= 0 and <= 1))
                throw new InvalidDataException("Проверьте имя человека, сторону, место и начальное утомление и недосып (0–1).");
            if (actors.GetValueOrDefault(p.Id) is { Local: true } local && p.Vehicle != local.Vehicle)
                throw new InvalidDataException($"Бортовой оператор «{p.Id}» должен находиться на машине «{local.Vehicle}».");
            long end = 0;
            foreach (var rest in p.Rest)
            {
                if (rest == null || rest.StartUs < end || rest.EndUs <= rest.StartUs)
                    throw new InvalidDataException($"Проверьте порядок и длительность перерывов и сна у «{p.Id}».");
                end = rest.EndUs;
            }
        }
        foreach (var f in functions)
            if (f.Actor != null && s.People.Any(p => p.Id == f.Actor && !p.Operator))
                throw new InvalidDataException($"Для управления требуется квалификация оператора у «{f.Actor}».");
    }

    public Staff(Scenario scenario, Journal journal, Func<long> now, IEnumerable<string>? reserved = null)
    {
        this.scenario = scenario;
        this.journal = journal;
        this.now = now;
        people = scenario.Personnel().ToDictionary(p => p.Id, p => new Person(p));
        foreach (var id in reserved ?? [])
            people[id].Data = people[id].Data with { InStock = true };
        foreach (var actor in scenario.Actors)
            if (actor.Human) people[actor.Actor].Duties = actor.InitialTasks.Length;
    }

    public long NextUs { get; private set; } = long.MaxValue;
    public PersonState[] View() => [.. people.Values.Select(p => p.At(now()))];

    public void Start() => Schedule(initial: true);

    public void Advance()
    {
        if (now() == NextUs) Schedule(initial: false);
    }

    private void Schedule(bool initial, bool restoring = false)
    {
        NextUs = long.MaxValue;
        foreach (var p in people.Values)
        {
            p.Rest = p.Profile.Rest.FirstOrDefault(r => r.EndUs > now());
            if (p.Rest is { } rest)
                NextUs = Math.Min(NextUs, rest.StartUs > now() ? rest.StartUs : rest.EndUs);
            if (!restoring) Refresh(p, initial);
        }
    }

    private void Refresh(Person p, bool force = false)
    {
        var duty = p.Current(now());
        if (!force && p.Data.Duty == duty) return;
        p.Data = p.At(now()) with { Duty = duty };
        p.SinceUs = now();
        var s = p.Data;
        journal.Add(now(), duty == Duty.Lost ? "person-lost" : "person-duty", s.Id,
            $"{PersonProfile.Label(duty)} · {s.Vehicle ?? "вне карты"}" + (s.Job == null ? "" : $" · {s.Job}"));
    }

    public void Lose(string vehicle)
    {
        foreach (var p in people.Values)
            if (p.Data.Vehicle == vehicle && p.Data.LostUs == null)
            {
                p.Data = p.Data with { LostUs = now(), Job = null };
                Refresh(p);
            }
    }

    private double Multiplier(Person p)
    {
        var (fatigue, debt) = p.Load(now());
        int second = scenario.Environment.At(now()).SecondOfDay;
        return 1 + .5 * fatigue + .25 * debt + (second is < 21_600 or >= 64_800 ? .25 : 0);
    }

    public bool CanDecide(string actor)
    {
        var multiplier = Multiplier(people[actor]);
        int cycles = multiplier < 1.25 ? 1 : multiplier < 1.75 ? 2 : 3;
        return now() / scenario.IntervalUs % cycles == 0;
    }

    public bool CanAct(string actor) => people[actor].Data is
        { Duty: Duty.Waiting or Duty.Working, Job: null };

    public void Assigned(string? actor, int delta, bool initial = false)
    {
        if (actor == null || !people.TryGetValue(actor, out var p)) return;
        p.Duties += delta;
        if (!initial) Refresh(p);
    }

    private const string Shift = "Подготовка смены";

    public string? Prepare(string actor, long durationUs)
    {
        var p = people[actor];
        if (!p.Profile.Operator) return "Нет квалификации оператора";
        if (p.Data.Duty != Duty.Waiting || p.Rest != null && now() + durationUs >= p.Rest.StartUs)
            return "Кандидат занят, отдыхает или недоступен";
        p.Data = p.Data with { Job = Shift };
        Refresh(p);
        return null;
    }

    public bool Prepared(string actor) => people[actor].Data is { Job: Shift, Duty: Duty.Working };

    public void Release(string actor)
    {
        var p = people[actor];
        p.Data = p.Data with { Job = null };
        Refresh(p);
    }
}
