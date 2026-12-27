using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nrtk;

public sealed partial record Build(string Id, int Version, AssemblyProfile Assembly, DriveProfile Drive,
    CameraProfile Camera, EffectProfile Effect, RadioProfile Radio, AssemblyDesign Design)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || Version <= 0)
            throw new InvalidDataException("Укажите название и положительный номер версии сборки.");
        if (Design == null) throw new InvalidDataException("Не задан состав сборки.");
        Assembly.Validate(fixedBattery: false);
        Drive.Validate();
        Camera.Validate();
        Radio.Validate();
        Design.Validate();
        Equipment.Validate(this);
        Payload.Validate(this);
    }
}

public sealed partial record Catalog(int Format, Build[] Builds);
public sealed record Placement(string Vehicle, string BuildId, int Version, Pose Start);
public sealed record Goal(string Side, Point Center, double RadiusM, FunctionKind Function);

public sealed record Scenario(int Format, string Map, int Seed, long DurationUs,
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
        if (Format != 1 || catalog.Format != 2 || Map != Terrain.Id)
            throw new InvalidDataException("Неизвестная версия файла или карта.");
        if (DurationUs <= 0 || IntervalUs <= 0 || CommandLifetimeUs <= 0)
            throw new InvalidDataException("Длительность, интервал решений и срок команды должны быть положительными.");
        if (Actors.Length != 2 || Vehicles.Length != 2 || Goals.Length != 2 ||
            Actors.Any(a => a is null) || Vehicles.Any(v => v is null) || Goals.Any(g => g is null) ||
            Actors[0].Side == Actors[1].Side || Actors[0].Actor == Actors[1].Actor ||
            Actors[0].Vehicle == Actors[1].Vehicle || Vehicles[0].Vehicle == Vehicles[1].Vehicle ||
            Goals[0].Side == Goals[1].Side)
            throw new InvalidDataException("Нужны две стороны, у каждой одна машина, оператор и цель.");

        var builds = new Dictionary<(string, int), Build>();
        foreach (var build in catalog.Builds)
        {
            if (build is null || !builds.TryAdd((build.Id, build.Version), build))
                throw new InvalidDataException("Проверьте имена и версии сборок.");
            build.Validate();
            var r = build.Radio;
            long txUs = (Math.Max(r.CommandBytes, r.ReadingBytes) * 1_000_000L + r.BytesPerSecond - 1) / r.BytesPerSecond;
            long[] times = [1_000_000, CommandLifetimeUs, build.Effect.Delivery.DelayUs,
                build.Effect.Delivery.BusyUs, build.Effect.Impact.OutageUs,
                txUs, r.LatencyUs, r.LifetimeUs];
            if (times.Max() > long.MaxValue - DurationUs)
                throw new InvalidDataException("Время события выходит за пределы модельных часов.");
        }

        return Actors.Select(actor =>
        {
            Operators.Validate(actor);
            var placement = Vehicles.SingleOrDefault(v => v.Vehicle == actor.Vehicle);
            var goal = Goals.SingleOrDefault(g => g.Side == actor.Side);
            if (placement is null || !builds.TryGetValue((placement.BuildId, placement.Version), out var build))
                throw new InvalidDataException($"Не найдена машина или версия сборки для {actor.Actor}.");
            if (!terrain.Contains(placement.Start.Position) || !terrain.Contains(actor.Destination))
                throw new InvalidDataException($"Недопустимая точка старта или назначения для {actor.Vehicle}.");
            if (goal is null || goal.RadiusM <= 0 || !terrain.Contains(goal.Center))
                throw new InvalidDataException($"Проверьте область цели стороны {actor.Side}.");
            return build;
        }).ToArray();
    }
}
