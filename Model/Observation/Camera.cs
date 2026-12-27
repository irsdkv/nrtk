namespace Nrtk;

public sealed record CameraProfile(double RangeMeters, double Quality, double ErrorMeters, double NavigationErrorMeters)
{
    public void Validate()
    {
        if (!double.IsFinite(RangeMeters) || RangeMeters <= 0 ||
            !double.IsFinite(Quality) || Quality is < 0 or > 1 ||
            !double.IsFinite(ErrorMeters) || ErrorMeters <= 0 ||
            !double.IsFinite(NavigationErrorMeters) || NavigationErrorMeters <= 0)
            throw new ArgumentException("Дальность и радиусы ошибок должны быть положительными, качество камеры — от 0 до 1.");
    }
}

public enum SensorChannel { Visual, Heat, Sound, Vibration, Radio, Radar, Rangefinder, Lidar }

public sealed record Processing(double Detect = 1, double Classify = 0, double Locate = 1)
{
    public void Validate()
    {
        if (Detect is not (>= 0 and <= 1) || Classify is not (>= 0 and <= 1) || Locate is not (>= 0 and <= 1))
            throw new ArgumentException("Вероятности обработки наблюдения должны быть от 0 до 1.");
    }
}

public sealed record SensorProfile(SensorChannel Channel, double? RangeM = null, double? Quality = null,
    double? ErrorM = null, int Band = 1, Processing? Automatic = null, bool BearingOnly = false)
{
    internal bool Active => Channel is SensorChannel.Radar or SensorChannel.Rangefinder or SensorChannel.Lidar;
}

public sealed record SignatureProfile(double Heat = 1, double HeatMask = 0, double Sound = 1,
    double Vibration = 1, double Radio = 1, int Band = 1);

public sealed record NavigationProfile(double Availability = 1, double DriftMPerSecond = 0);

public sealed partial record ActorProfile
{
    public Processing? Interpretation { get; init; }
}

public sealed partial record Build
{
    public SensorProfile[] Sensors { get; init; } = [new(SensorChannel.Visual)];
    public SignatureProfile Signature { get; init; } = new();
    public NavigationProfile Navigation { get; init; } = new();

    public void ValidateSensors()
    {
        if (Sensors.Length == 0 || Sensors.Any(s => s == null || !Enum.IsDefined(s.Channel) || s.Band <= 0) ||
            Sensors.DistinctBy(s => s.Channel).Count() != Sensors.Length)
            throw new ArgumentException("Проверьте каналы наблюдения, их уникальность и диапазоны.");
        foreach (var sensor in Sensors)
        {
            new CameraProfile(sensor.RangeM ?? Camera.RangeMeters, sensor.Quality ?? Camera.Quality,
                sensor.ErrorM ?? Camera.ErrorMeters, Camera.NavigationErrorMeters).Validate();
            sensor.Automatic?.Validate();
        }

        if (Signature.Heat is not (>= 0 and <= 1) || Signature.HeatMask is not (>= 0 and <= 1) ||
            Signature.Sound is not (>= 0 and <= 1) || Signature.Vibration is not (>= 0 and <= 1) ||
            Signature.Radio is not (>= 0 and <= 1) || Signature.Band <= 0)
            throw new ArgumentException("Проверьте уровни сигналов, тепловую маскировку и диапазон передатчика.");
        if (Navigation.Availability is not (>= 0 and <= 1) ||
            !double.IsFinite(Navigation.DriftMPerSecond) || Navigation.DriftMPerSecond < 0)
            throw new ArgumentException("Проверьте доступность и скорость накопления ошибки навигации.");
    }

    public Build StandaloneSensor(SensorChannel channel)
    {
        string name = channel switch
        {
            SensorChannel.Visual => "Автономная камера",
            SensorChannel.Sound => "Детектор шума",
            _ => throw new ArgumentOutOfRangeException(nameof(channel))
        };
        var design = AssemblyDesign.Standard();
        var parts = design.Parts.Where(p => p.Id is "hull" or "camera" or "controller" or "battery" or "radio")
            .Select(p => p.Id == "camera" ? p with { Profile = p.Profile with { Name = name } } : p).ToArray();
        bool Keep(string id) => parts.Any(p => p.Id == id);
        return this with
        {
            Id = name, Version = 1, Flight = null, Launch = null, Assembly = Assembly with { Charges = 0 },
            Design = new(parts, [.. design.Connections.Where(c => Keep(c.From) && Keep(c.To))],
                ["hull", "controller"], 13, 20),
            Sensors = [new(channel, RangeM: 150, BearingOnly: channel == SensorChannel.Sound,
                Automatic: new(Classify: .9))]
        };
    }
}
