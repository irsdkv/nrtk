namespace Nrtk;

public sealed record CameraProfile(double RangeMeters, double Quality, double ErrorMeters, double NavigationErrorMeters)
{
    public void Validate() => Validate(RangeMeters, Quality, ErrorMeters, NavigationErrorMeters);

    internal static void Validate(double? range, double? quality, double? error, double? navigationError)
    {
        if (range is not (> 0 and <= double.MaxValue) || quality is not (>= 0 and <= 1) ||
            error is not (> 0 and <= double.MaxValue) || navigationError is not (null or > 0 and <= double.MaxValue))
            throw new ArgumentException("Дальность и радиусы ошибок должны быть положительными, качество камеры — от 0 до 1.");
    }
}

public enum SensorChannel { Visual, Heat, Sound, Vibration, Radio, Radar, Rangefinder, Lidar }

public sealed record Processing(double Detect = 1, double Classify = 0, double Locate = 1)
{
    internal static readonly Processing Default = new();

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
    internal Processing EffectiveProcessing => Automatic ?? Processing.Default;
    internal bool Active => Channel is SensorChannel.Radar or SensorChannel.Rangefinder or SensorChannel.Lidar;

    // A detached channel needs its own measurements. Navigation belongs to the vehicle.
    internal void Validate(CameraProfile? defaults)
    {
        CameraProfile.Validate(RangeM ?? defaults?.RangeMeters, Quality ?? defaults?.Quality,
            ErrorM ?? defaults?.ErrorMeters, defaults?.NavigationErrorMeters);
        if (Resistance is not (>= 0 and <= 1) || Channel != SensorChannel.Radio && Resistance != 0)
            throw new ArgumentException("Устойчивость сканера от 0 до 1 задаётся только для радиоприёма.");
        if (RadioFix is { } fix && (Channel != SensorChannel.Radio || !Enum.IsDefined(fix)))
            throw new ArgumentException("Выберите допустимый способ определения положения для радиоприёмника.");
        Automatic?.Validate();
    }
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
        foreach (var sensor in Sensors) sensor.Validate(Camera);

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
