namespace Nrtk;

public sealed record RestPeriod(long StartUs, long EndUs, bool Sleep);

public sealed record PersonProfile(string Id, string Side, bool Operator, bool Technician,
    double Fatigue, double SleepDebt, string? Vehicle = null)
{
    public RestPeriod[] Rest { get; init; } = [];

    public static string Label(Duty duty) => duty switch
    {
        Duty.Waiting => "Ожидание",
        Duty.Working => "Работа",
        Duty.Break => "Перерыв",
        Duty.Sleeping => "Сон",
        Duty.Lost => "Игровая потеря",
        _ => throw new ArgumentOutOfRangeException(nameof(duty))
    };
}

public enum Duty { Waiting, Working, Break, Sleeping, Lost }
public sealed record PersonState(string Id, string Side, string? Vehicle, Duty Duty,
    double Fatigue, double SleepDebt, long OnMapWorkUs, long OffMapWorkUs,
    long WaitUs, long BreakUs, long SleepUs, string? Job, long? LostUs)
{
    // Equivalent time at full load is distinct from elapsed time on the job.
    public double Load { get; init; }
    public double EffortUs { get; init; }
    public bool InStock { get; init; }
    public string? Reservation { get; init; }
}

public sealed partial record Scenario
{
    public PersonProfile[] People { get; init; } = [];

    // A human actor denotes a person even in a compact scenario. An explicit
    // profile replaces that person's starting conditions and never adds a copy.
    public PersonProfile[] Personnel() =>
        [.. People, .. Actors.Where(a => a.Human && !People.Any(p => p.Id == a.Actor))
            .Select(a => new PersonProfile(a.Actor, a.Side, true, false, 0, 0, a.Local ? a.Vehicle : null))];
}

public sealed partial class Episode
{
    private readonly Staff staff;
    public PersonState[] People => staff.View();
}
