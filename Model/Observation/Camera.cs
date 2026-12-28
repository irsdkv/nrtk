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
    double? ErrorM = null, int Band = 1, Processing? Automatic = null, bool BearingOnly = false, double Resistance = 0,
    string? Part = null, RadioFix? RadioFix = null)
{
    internal bool Active => Channel is SensorChannel.Radar or SensorChannel.Rangefinder or SensorChannel.Lidar;
}

public sealed record SignatureProfile(double Heat = 1, double HeatMask = 0, double Sound = 1,
    double Vibration = 1, double Radio = 1, int Band = 1, double Resistance = 0, double? RangeM = null)
{
    public void Validate()
    {
        if (Heat is not (>= 0 and <= 1) || HeatMask is not (>= 0 and <= 1) ||
            Sound is not (>= 0 and <= 1) || Vibration is not (>= 0 and <= 1) ||
            Radio is not (>= 0 and <= 1) || Band <= 0 || Resistance is not (>= 0 and <= 1) ||
            RangeM is double range && (!double.IsFinite(range) || range <= 0))
            throw new ArgumentException("Проверьте уровни сигналов, маскировку, диапазон, дальность и устойчивость радиостанции.");
    }
}

public sealed record NavigationProfile(double Availability = 1, double DriftMPerSecond = 0,
    int? Band = null, double Resistance = 0);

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
        var cameras = Design.Providers(FunctionKind.Camera).Select(p => p.Id).ToHashSet();
        if (Sensors.Length == 0 || Sensors.Any(s => s == null || !Enum.IsDefined(s.Channel) || s.Band <= 0) ||
            Sensors.DistinctBy(s => (SensorPart(s), s.Channel)).Count() != Sensors.Length ||
            Sensors.Any(s => s.Part != null && !cameras.Contains(s.Part) || s.Part == null && cameras.Count > 1) ||
            cameras.Except(Sensors.Select(SensorPart)).Any())
            throw new ArgumentException("Проверьте привязку каналов к датчикам, уникальность и диапазоны.");
        foreach (var sensor in Sensors)
        {
            new CameraProfile(sensor.RangeM ?? Camera.RangeMeters, sensor.Quality ?? Camera.Quality,
                sensor.ErrorM ?? Camera.ErrorMeters, Camera.NavigationErrorMeters).Validate();
            if (sensor.Resistance is not (>= 0 and <= 1) ||
                sensor.Channel != SensorChannel.Radio && sensor.Resistance != 0)
                throw new ArgumentException("Устойчивость сканера от 0 до 1 задаётся только для радиоприёма.");
            if (sensor.RadioFix is { } fix && (sensor.Channel != SensorChannel.Radio || !Enum.IsDefined(fix)))
                throw new ArgumentException("Выберите допустимый способ определения положения для радиоприёмника.");
            sensor.Automatic?.Validate();
        }

        Signature.Validate();
        if (Navigation.Band is <= 0 || Navigation.Resistance is not (>= 0 and <= 1) ||
            Navigation.Availability is not (>= 0 and <= 1) ||
            !double.IsFinite(Navigation.DriftMPerSecond) || Navigation.DriftMPerSecond < 0)
            throw new ArgumentException("Проверьте доступность, накопление ошибки, диапазон и устойчивость навигации.");
    }

    public Build StandaloneSensor(SensorChannel channel)
    {
        string name = channel switch
        {
            SensorChannel.Visual => "Автономная камера",
            SensorChannel.Sound => "Детектор шума",
            SensorChannel.Radio => "Сканер активности",
            _ => throw new ArgumentOutOfRangeException(nameof(channel))
        };
        var design = StationDesign(camera: true);
        var parts = design.Parts
            .Select(p => p.Id == "camera" ? p with { Profile = p.Profile with { Name = name } } : p).ToArray();
        return this with
        {
            Id = name, Version = 1, Flight = null, Launch = null, RemoteNodes = null,
            Assembly = Assembly with { Charges = 0 }, Payloads = [],
            Design = design with { Parts = parts },
            Sensors = [new(channel, RangeM: 150, BearingOnly: channel is SensorChannel.Sound or SensorChannel.Radio,
                Automatic: new(Classify: .9))]
        };
    }

    private static AssemblyDesign StationDesign(bool camera)
    {
        var design = AssemblyDesign.Standard();
        bool Keep(string id) => id is "hull" or "controller" or "battery" or "radio" || camera && id == "camera";
        return new([.. design.Parts.Where(p => Keep(p.Id))],
            [.. design.Connections.Where(c => Keep(c.From) && Keep(c.To))], ["hull", "controller"], 13, 20);
    }
}
