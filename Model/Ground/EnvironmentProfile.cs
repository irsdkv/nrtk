namespace Nrtk;

public sealed partial record Scenario
{
    public EnvironmentProfile Environment { get; init; } = new();

    // Availability is declared independently of the state of buildings.
    // Using the grid still requires a connection and a source of power.
    public bool GridPowerAvailable { get; init; }

    internal void ValidateEnvironment()
    {
        if (Environment == null) throw new InvalidDataException("Не заданы условия среды.");
        Environment.Validate();
    }
}

// Fog and cloud losses are fractions of the incoming signal, from 0 to 1.
// Channels select which losses apply. Cloud height uses absolute map metres.
public sealed record WeatherChange(long AtUs, double Fog, double Clouds, double CloudBaseM);

public readonly record struct Ambient(int SecondOfDay, double Daylight, double Fog, double Clouds, double CloudBaseM)
{
    public double CloudLoss(double fromZ, double toZ) => Math.Max(fromZ, toZ) >= CloudBaseM ? Clouds : 0;
}

public sealed record EnvironmentProfile
{
    public int StartSecond { get; init; } = 43_200;
    public double DayLight { get; init; } = 1;
    public double NightLight { get; init; } = .2;
    public WeatherChange[] Weather { get; init; } = [];

    public void Validate()
    {
        if (StartSecond is < 0 or >= 86_400 || Weather == null)
            throw new InvalidDataException("Укажите время начала в секундах от полуночи (0–86399) и расписание погоды.");
        if (DayLight is not (>= 0 and <= 1) || NightLight is not (>= 0 and <= 1))
            throw new InvalidDataException("Дневная и ночная освещённость должны быть от 0 до 1.");
        long previous = -1;
        foreach (var change in Weather)
        {
            if (change == null || change.AtUs <= previous ||
                !(change.Fog is >= 0 and <= 1 && change.Clouds is >= 0 and <= 1) ||
                !double.IsFinite(change.CloudBaseM) || change.CloudBaseM < 0)
                throw new InvalidDataException("Время погоды должно возрастать от 0 мкс. Туман и облачность — от 0 до 1, высота облаков — от 0 м.");
            previous = change.AtUs;
        }
    }

    // Sample the episode clock directly, including when resuming or skipping
    // idle intervals. Each change replaces the weather until the next one.
    public Ambient At(long nowUs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(nowUs);
        int second = (int)((StartSecond + nowUs / 1_000_000) % 86_400);
        double light = second is >= 21_600 and < 64_800 ? DayLight : NightLight;
        for (int i = Weather.Length - 1; i >= 0; i--)
        {
            var w = Weather[i];
            if (w.AtUs <= nowUs) return new(second, light, w.Fog, w.Clouds, w.CloudBaseM);
        }
        return new(second, light, 0, 0, 0);
    }
}
