using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nrtk;

public sealed partial record Build(string Id, int Version, AssemblyProfile Assembly, DriveProfile Drive,
    CameraProfile Camera, EffectProfile Effect, RadioProfile Radio, AssemblyDesign Design)
{
    [JsonIgnore] internal double DriveFloorWatts => Flight == null ? Drive.IdleWatts : 0;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || Version <= 0)
            throw new InvalidDataException("Укажите название и положительный номер версии сборки.");
        if (Design == null) throw new InvalidDataException("Не задан состав сборки.");
        Assembly.Validate(fixedBattery: false);
        Drive.Validate();
        Flight?.Validate(Drive.MaxWatts);
        Launch?.Validate(this);
        Camera.Validate();
        ValidateSensors();
        Radio.Validate();
        Design.Validate();
        if (Flight != null && Design.Parts.Any(p => Design.Towed(p.Id)))
            throw new InvalidDataException("Воздушный аппарат не может буксировать груз по земле. Перенесите груз на борт.");
        Equipment.Validate(this);
        Payload.Validate(this);
        ValidateTerminals();
    }
}

public sealed partial record Catalog(int Format, Build[] Builds);
public sealed partial record Placement(string Vehicle, string BuildId, int Version, Pose Start);
public sealed record Goal(string Side, Point Center, double RadiusM, FunctionKind Function, string[]? Vehicles = null);

public sealed partial record Scenario(int Format, string Map, int Seed, long DurationUs,
    long IntervalUs, long CommandLifetimeUs, Placement[] Vehicles, ActorProfile[] Actors, Goal[] Goals)
{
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

    // Resolve exactly one version for each fixed assignment, in scenario actor order.
    internal Build[] Resolve(Catalog catalog, Terrain terrain)
    {
        if (Format != 1 || catalog.Format != 2 || Map != terrain.MapId)
            throw new InvalidDataException("Неизвестная версия файла или карта.");
        ValidateEnvironment();
        if (DurationUs <= 0 || IntervalUs <= 0 || CommandLifetimeUs <= 0)
            throw new InvalidDataException("Длительность, интервал решений и срок команды должны быть положительными.");
        if (Actors.Length != Vehicles.Length || Goals.Length != 2 ||
            Actors.Any(a => a is null) || Vehicles.Any(v => v is null) || Goals.Any(g => g is null) ||
            Actors.DistinctBy(a => a.Actor).Count() != Actors.Length ||
            Actors.DistinctBy(a => a.Vehicle).Count() != Actors.Length ||
            Vehicles.DistinctBy(v => v.Vehicle).Count() != Vehicles.Length ||
            Goals[0].Side == Goals[1].Side)
            throw new InvalidDataException("Для двух сторон нужны разные цели и по одному оператору на машину.");

        foreach (var goal in Goals)
        {
            var side = Actors.Where(a => a.Side == goal.Side).Select(a => a.Vehicle).ToHashSet();
            if (goal.RadiusM <= 0 || !terrain.Contains(goal.Center) ||
                (goal.Vehicles is { } selected
                    ? selected.Length == 0 || selected.Any(id => !side.Remove(id))
                    : side.Count != 1))
                throw new InvalidDataException($"Проверьте область и список машин для цели стороны {goal.Side}.");
        }

        Knowledge.Validate(this);
        Delivery.Validate(this);
        Board.Validate(this);
        var addresses = Actors.SelectMany(a => new[] { a.Actor, a.Vehicle })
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
            long[] times = [1_000_000, CommandLifetimeUs, build.Effect.Delivery.DelayUs,
                build.Effect.Delivery.BusyUs, build.Effect.Impact.OutageUs, build.Effect.Impact.Zone?.DurationUs ?? 0,
                txUs, r.LatencyUs, r.LifetimeUs];
            if (times.Max() > long.MaxValue - DurationUs)
                throw new InvalidDataException("Время события выходит за пределы модельных часов.");
        }

        return Actors.Select(actor =>
        {
            Operators.Validate(actor);
            if (actor.Briefing is { } note && (string.IsNullOrWhiteSpace(note.Text) ||
                !actor.Addresses.Any(a => a.Address == note.Address) || note.Scope != null &&
                !Boards.Any(b => b.Grants.Any(g => g.Actor == actor.Actor && g.Scope == note.Scope))))
                throw new InvalidDataException($"Проверьте адрес, текст и раздел донесения для {actor.Actor}.");
            actor.Interpretation?.Validate();
            if (actor.FieldTarget is { } target && (!target.Finite() || !terrain.Contains(new(target.X, target.Y))))
                throw new InvalidDataException($"Проверьте назначенный участок оператора {actor.Actor}.");
            var placement = Vehicles.SingleOrDefault(v => v.Vehicle == actor.Vehicle);
            if (!Goals.Any(g => g.Side == actor.Side))
                throw new InvalidDataException($"Не задана цель стороны {actor.Side}.");
            if (placement is null || !builds.TryGetValue((placement.BuildId, placement.Version), out var build))
                throw new InvalidDataException($"Не найдена машина или версия сборки для {actor.Actor}.");
            if (!terrain.Contains(placement.Start.Position) || !terrain.Contains(actor.Destination))
                throw new InvalidDataException($"Недопустимая точка старта или назначения для {actor.Vehicle}.");
            try { Flight.Validate(actor, build); }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"{actor.Vehicle} · {build.Id} · {error.Message}", error);
            }
            return build;
        }).ToArray();
    }
}
