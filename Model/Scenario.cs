using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nrtk;

public sealed partial record Build(string Id, int Version, AssemblyProfile Assembly, DriveProfile Drive,
    CameraProfile Camera, EffectProfile Effect, RadioProfile Radio, AssemblyDesign Design)
{
    // A powered controller serves this many autonomous decisions per interval.
    public int ComputeSlots { get; init; } = 4;

    [JsonIgnore] internal double DriveFloorWatts => Flight == null ? Drive.IdleWatts : 0;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || Version <= 0)
            throw new InvalidDataException("Укажите название и положительный номер версии сборки.");
        if (Design == null) throw new InvalidDataException("Не задан состав сборки.");
        if (ComputeSlots <= 0)
            throw new InvalidDataException("Укажите положительное число решений бортового контроллера за интервал.");
        Assembly.Validate(fixedBattery: false);
        Drive.Validate();
        Flight?.Validate(Drive.MaxWatts);
        Launch?.Validate(this);
        Camera.Validate();
        Design.Validate();
        ValidateSensors();
        ValidatePayloads();
        Radio.Validate();
        if (Flight != null && Design.Parts.Any(p => Design.Towed(p.Id)))
            throw new InvalidDataException("Воздушный аппарат не может буксировать груз по земле. Перенесите груз на борт.");
        Equipment.Validate(this);
        Payload.Validate(this);
        ValidateTerminals();
        foreach (var part in Design.Parts)
        foreach (var kind in part.Profile.IntakeWork())
            if (!WorkOrder.CanRequire(this, part, kind))
                throw new InvalidDataException($"«{Id}» · {part.Profile.Name}. Для этой части недоступна обязательная работа «{WorkOrder.Label(kind)}».");
    }
}

public sealed partial record Catalog(int Format, Build[] Builds);
public sealed partial record Placement(string Vehicle, string BuildId, int Version, Pose Start)
{
    public string? Side { get; init; }
    public PartCondition[] Conditions { get; init; } = [];
    public int? Charges { get; init; }
}
public sealed record PartCondition(string Part, double? Durability = null, long OutageUntilUs = 0,
    decimal? EnergyUj = null, decimal? FuelMl = null);
public sealed record Goal(string Side, Point Center, double RadiusM, FunctionKind Function, string[]? Vehicles = null);

public sealed partial record Scenario(int Format, string Map, int Seed, long DurationUs,
    long IntervalUs, long CommandLifetimeUs, Placement[] Vehicles, ActorProfile[] Actors, Goal[] Goals)
{
    public string? PlayerSide { get; init; }
    public string? EndWhen { get; init; }

    private static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static T Read<T>(string json) where T : class
    {
        if (typeof(T) == typeof(Catalog))
        {
            using var file = JsonDocument.Parse(json);
            if (!file.RootElement.TryGetProperty("Format", out var version) || version.GetInt32() != 2)
                throw new InvalidDataException("Нужен каталог формата 2 с профилями доставки, нагрузки и воздействия.");
        }
        return JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("Пустой документ.");
    }

    public static string Write<T>(T value) where T : class => JsonSerializer.Serialize(value, Options);

    // A standalone device declares a side even when no actor uses it as their primary machine.
    public string SideOf(string vehicle) =>
        Vehicles.FirstOrDefault(v => v.Vehicle == vehicle)?.Side ??
        Actors.FirstOrDefault(a => a.Vehicle == vehicle)?.Side ??
        throw new InvalidDataException($"Укажите сторону машины «{vehicle}».");
    internal Build[] Resolve(Catalog catalog, Terrain terrain)
    {
        if (Format != 1 || catalog.Format != 2 || Map != terrain.MapId)
            throw new InvalidDataException("Неизвестная версия файла или карта.");
        ValidateEnvironment();
        if (DurationUs <= 0 || IntervalUs <= 0 || CommandLifetimeUs <= 0)
            throw new InvalidDataException("Длительность, интервал решений и срок команды должны быть положительными.");
        if (Goals.Length != 2 ||
            Actors.Any(a => a is null) || Vehicles.Any(v => v is null) || Goals.Any(g => g is null) ||
            Actors.DistinctBy(a => a.Actor).Count() != Actors.Length ||
            Vehicles.Any(v => string.IsNullOrWhiteSpace(v.Vehicle)) ||
            Vehicles.DistinctBy(v => v.Vehicle).Count() != Vehicles.Length ||
            Goals[0].Side == Goals[1].Side)
            throw new InvalidDataException("Проверьте имена машин и акторов и цели обеих сторон.");

        foreach (var goal in Goals)
        {
            var side = Vehicles.Select(v => v.Vehicle).Where(id => SideOf(id) == goal.Side).ToHashSet();
            if (!Enum.IsDefined(goal.Function) || goal.Function == FunctionKind.Mechanics)
                throw new InvalidDataException($"Для цели стороны «{TeamNames.Name(goal.Side)}» нужна функция оборудования.");
            // Even inactive coordinates travel through scenario and checkpoint JSON.
            if (!double.IsFinite(goal.Center.X) || !double.IsFinite(goal.Center.Y) || !double.IsFinite(goal.RadiusM) ||
                UsesGoalArea(goal) && (goal.RadiusM <= 0 || !terrain.Contains(goal.Center)) ||
                (goal.Vehicles is { } selected
                    ? selected.Length == 0 && !CommandModel || selected.Any(id => !side.Remove(id))
                    : side.Count != 1))
                throw new InvalidDataException($"Проверьте область и список машин для цели стороны «{TeamNames.Name(goal.Side)}».");
        }

        if (EndWhen != null && !Goals.Any(g => g.Side == EndWhen))
            throw new InvalidDataException("Выберите сторону для досрочной остановки по цели.");
        Contest?.Validate(this);
        if (PlayerSide != null && !Actors.Any(a => a.Side == PlayerSide))
            throw new InvalidDataException("Выберите сторону с доступными акторами.");
        Organization.Validate(this);
        Staff.Validate(this, Controls.Resolve(this).Functions);
        Knowledge.Validate(this);
        Delivery.Validate(this);
        Board.Validate(this);
        var addresses = Actors.Select(a => a.Actor).Concat(Vehicles.Select(v => v.Vehicle))
            .Concat(Boards.Select(b => b.Address)).Concat(Groups.Select(g => g.Name)).ToArray();
        if (addresses.Distinct().Count() != addresses.Length)
            throw new InvalidDataException("Адреса акторов, машин, групп и сервисов должны различаться.");

        var builds = new Dictionary<(string, int), Build>();
        foreach (var build in catalog.Builds)
        {
            if (build is null || !builds.TryAdd((build.Id, build.Version), build))
                throw new InvalidDataException("Проверьте имена и версии сборок.");
            build.Validate();
            var r = build.Radio;
            long txUs = (Math.Max(r.CommandBytes, r.ReadingBytes) * 1_000_000L + r.BytesPerSecond - 1) / r.BytesPerSecond;
            long[] times = [1_000_000, CommandLifetimeUs, txUs, r.LatencyUs, r.LifetimeUs,
                .. build.PayloadOptions().SelectMany(p => new[] { p.Effect.Delivery.DelayUs,
                    p.Effect.Delivery.BusyUs, p.Effect.Impact.OutageUs, p.Effect.Impact.Zone?.DurationUs ?? 0 })];
            if (times.Max() > long.MaxValue - DurationUs)
                throw new InvalidDataException("Время события выходит за пределы модельных часов.");
        }

        foreach (var actor in Actors)
        {
            Operators.Validate(actor);
            actor.Program.Validate();
            if (actor.Side == PlayerSide && !actor.Program.AcceptsText)
                throw new InvalidDataException($"Актору «{actor.Actor}» нужна программа с поддержкой текста.");
            if (actor.Briefing is { } note && (string.IsNullOrWhiteSpace(note.Text) ||
                !actor.Addresses.Any(a => a.Address == note.Address) || note.Scope != null &&
                !Boards.Any(b => b.Grants.Any(g => g.Actor == actor.Actor && g.Scope == note.Scope))))
                throw new InvalidDataException($"Проверьте адрес, текст и раздел донесения для {actor.Actor}.");
            actor.Interpretation?.Validate();
            if (actor.FieldTarget is { } target && (!target.Finite() || !terrain.Contains(new(target.X, target.Y))))
                throw new InvalidDataException($"Проверьте назначенный участок оператора {actor.Actor}.");
            if (!Goals.Any(g => g.Side == actor.Side) || !terrain.Contains(actor.Destination) ||
                (actor.Vehicle.Length > 0
                    ? !Vehicles.Any(v => v.Vehicle == actor.Vehicle) || SideOf(actor.Vehicle) != actor.Side
                    : actor.CanDrive || actor.CanUsePayload || actor.CanManageNodes || actor.Flight != null))
                throw new InvalidDataException($"Проверьте сторону, назначение и цель актора «{actor.Actor}».");
        }
        Nrtk.Stock.Validate(this, catalog);
        Works.Validate(this, catalog);
        Supply.Validate(this, catalog);
        Prices.ValidateBudget(this, catalog);
        return Vehicles.Select(placement =>
        {
            if (!Goals.Any(g => g.Side == SideOf(placement.Vehicle)) || !terrain.Contains(placement.Start.Position) ||
                !builds.TryGetValue((placement.BuildId, placement.Version), out var build))
                throw new InvalidDataException($"Проверьте сторону, старт и версию сборки для «{placement.Vehicle}».");
            foreach (var actor in Actors.Where(a => a.Vehicle == placement.Vehicle))
            {
                try { Flight.Validate(actor, build); }
                catch (InvalidDataException error)
                {
                    throw new InvalidDataException($"{actor.Vehicle} · {build.Id} · {error.Message}", error);
                }
            }
            return build;
        }).ToArray();
    }
}
