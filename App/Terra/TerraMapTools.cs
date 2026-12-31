using System.Text.Json;

namespace Nrtk;

internal sealed class TerraMapTools : ITerraToolModule
{
    public IReadOnlyList<TerraTool> Tools { get; } =
    [
        new("map", "Известная подготовленная карта: границы, постоянная сетка, рельеф и покрытия, вода, переправы и препятствия. " +
            "area задаётся в метрах: west/north/east/south, X растёт на восток, Y на юг; cell выбирает квадрат вместо area. " +
            "layers: relief, surfaces, landmarks; без layers выдаются покрытия и ориентиры, relief запрашивается отдельно. " +
            "Пример: {\"cell\":\"A1\",\"layers\":[\"relief\",\"surfaces\",\"landmarks\"]}. " +
            "Не содержит живых машин, скрытых препятствий или частных сведений о цели. Ошибки области исправляются по grid.",
            TerraToolJson.Schema("""
            {"type":"object","properties":{"area":{"anyOf":[{"type":"object","properties":{"west":{"type":"number"},"north":{"type":"number"},"east":{"type":"number"},"south":{"type":"number"}},"required":["west","north","east","south"],"additionalProperties":false},{"type":"null"}]},"cell":{"type":["string","null"]},"layers":{"anyOf":[{"type":"array","items":{"type":"string","enum":["relief","surfaces","landmarks"]}},{"type":"null"}]}},"additionalProperties":false}
            """), Research: true),
        new("grid", "Постоянная сетка карты: A1 на юго-западе, буквы на восток, числа на север. " +
            "Шаг и адреса не меняются при увеличении карты. Без параметров возвращает привязку, шаг и размеры; " +
            "cell возвращает метрические границы и центр квадрата; point {x,y} — его адрес. " +
            "Пример: {\"cell\":\"A1\"}. Только одна из cell/point. Неизвестный адрес не выбирает запасную точку.",
            TerraToolJson.Schema("""
            {"type":"object","properties":{"cell":{"type":["string","null"]},"point":{"anyOf":[{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"}},"required":["x","y"],"additionalProperties":false},{"type":"null"}]}},"additionalProperties":false}
            """)),
        new("route", "Проверка пути конкретной известной машины по доступной карте и её начальной конфигурации. " +
            "vehicle обязателен; from {x,y} в метрах либо null для последнего полученного положения. " +
            "Только при подготовке без донесения null использует объявленную начальную позицию введённой машины; склад не считается введённым. " +
            "назначение — ровно одно из to {x,y} или cell (центр квадрата). " +
            "Пример: {\"vehicle\":\"машина\",\"from\":null,\"cell\":\"B2\"}. " +
            "Возвращает точки, длину в метрах, оценку секунд, неопределённые участки и stateEvidence с исходным временем, возрастом и подтверждённым состоянием движения; positionSampleUs/positionAgeUs отдельно показывают давность положения. " +
            "Без донесения stateEvidence.source=unconfirmed: исправность не подтверждена. startSource различает заданную, начальную и полученную точку. " +
            "Не выдаёт приказ и не обновляет телеметрию. " +
            "Неизвестные живые препятствия, текущие энергия, нагрузка и повороты не проверяются. " +
            "Неудача поиска означает отсутствие найденного известного прохода, а не скрытую причину. " +
            "Для исправления проверьте grid/map и доступную конфигурацию; допуск и исполнение подтверждаются отдельно.",
            TerraToolJson.Schema("""
            {"type":"object","properties":{"vehicle":{"type":"string"},"from":{"anyOf":[{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"}},"required":["x","y"],"additionalProperties":false},{"type":"null"}]},"to":{"anyOf":[{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"}},"required":["x","y"],"additionalProperties":false},{"type":"null"}]},"cell":{"type":["string","null"]}},"required":["vehicle"],"additionalProperties":false}
            """), Research: true),
        new("cover", "Оценка достижимого известного укрытия наземной машины от заданной точки threat {x,y}, maxSeconds — модельные секунды. " +
            "vehicle обязателен; from {x,y} либо последнее полученное положение. " +
            "Проверяется прерывание известной низкой линии видимости и оценка пути в срок; это не защита от любого оборудования. " +
            "Пример: {\"vehicle\":\"машина\",\"from\":null,\"threat\":{\"x\":100,\"y\":80},\"maxSeconds\":20}. " +
            "Возвращает destination, route и известный ориентир, либо found=false. Без подходящего места программа применяет явно выбранный запасной режим. " +
            "Чтение не двигает машину. Скрытое положение соперника не уточняется.",
            TerraToolJson.Schema("""
            {"type":"object","properties":{"vehicle":{"type":"string"},"from":{"anyOf":[{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"}},"required":["x","y"],"additionalProperties":false},{"type":"null"}]},"threat":{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"}},"required":["x","y"],"additionalProperties":false},"maxSeconds":{"type":"number","minimum":0}},"required":["vehicle","threat","maxSeconds"],"additionalProperties":false}
            """), Research: true)
    ];

    public object Invoke(TerraToolContext context, string name, JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object)
            return Error("invalid_arguments", "arguments", "Параметры должны быть объектом.", "Откройте help для этого инструмента.", name);
        if (CommandMap.For(context.View) is not { } ground)
            return Error("map_unavailable", "map", "Этому штабу не выдана карта.", "Проверьте briefing.", name);
        var grid = GameGrid.For(ground);
        return name switch
        {
            "map" => Map(context.View, args, ground, grid),
            "grid" => Grid(args, grid),
            "route" => Route(context.View, args, grid, context.Preparing),
            "cover" => Cover(context.View, args, context.Preparing),
            _ => Error("unknown_tool", "name", "Такого инструмента карты нет.", "Используйте map, grid, route или cover.", "map")
        };
    }

    private static object Map(ActorView view, JsonElement args, Terrain terrain, GameGrid grid)
    {
        MapArea? area = null;
        bool hasArea = Value(args, "area", out var region), hasCell = Value(args, "cell", out var address);
        if (hasArea && hasCell) return Error("ambiguous_area", "area", "Одновременно заданы area и cell.", "Оставьте один способ выбора области.", "map");
        if (hasArea)
        {
            if (region.ValueKind != JsonValueKind.Object || !Number(region, "west", out double west) ||
                !Number(region, "north", out double north) || !Number(region, "east", out double east) ||
                !Number(region, "south", out double south) || west < 0 || north < 0 || east > terrain.Width ||
                south > terrain.Height || west > east || north > south)
                return Error("invalid_area", "area", "Область не задана полностью или выходит за карту.", "Задайте west ≤ east и north ≤ south в метрических границах grid.", "map");
            area = new(west, north, east, south);
        }
        if (hasCell)
        {
            if (address.ValueKind != JsonValueKind.String || grid.Find(address.GetString()!) is not { } cell)
                return Error("unknown_cell", "cell", "Квадрат не найден на известной карте.", "Уточните адрес через grid.", "map");
            area = cell.Bounds;
        }
        var layers = new HashSet<string>(["surfaces", "landmarks"], StringComparer.Ordinal);
        if (Value(args, "layers", out var requested))
        {
            if (requested.ValueKind != JsonValueKind.Array || requested.EnumerateArray().Any(l =>
                    l.ValueKind != JsonValueKind.String || l.GetString() is not ("relief" or "surfaces" or "landmarks")))
                return Error("unknown_layer", "layers", "Неизвестный слой карты.", "Допустимы relief, surfaces, landmarks.", "map");
            layers = requested.EnumerateArray().Select(l => l.GetString()!).ToHashSet(StringComparer.Ordinal);
        }
        return TerraToolJson.Success(CommandMap.Map(view, area, layers.Contains("relief"), layers.Contains("surfaces"), layers.Contains("landmarks")));
    }

    private static object Grid(JsonElement args, GameGrid grid)
    {
        bool hasCell = Value(args, "cell", out var address), hasPoint = Value(args, "point", out var point);
        if (hasCell && hasPoint) return Error("ambiguous_location", "point", "Заданы и адрес, и точка.", "Оставьте cell или point.", "grid");
        if (!hasCell && !hasPoint) return TerraToolJson.Success(grid);
        var cell = hasCell ? address.ValueKind == JsonValueKind.String ? grid.Find(address.GetString()!) : null :
            ReadPoint(point, out var at) ? grid.At(at) : null;
        return cell != null ? TerraToolJson.Success(cell) :
            Error("unknown_cell", hasCell ? "cell" : "point", "Место не найдено на карте.", "Проверьте границы и шаг grid.", "grid");
    }

    private static object Route(ActorView view, JsonElement args, GameGrid grid, bool preparing)
    {
        if (!Vehicle(args, out var vehicle)) return Error("vehicle_required", "vehicle", "Нужна машина.", "Укажите известную собственную машину из roster.", "route");
        if (!From(view, args, vehicle, preparing, out var from, out var startSource)) return Error("position_unavailable", "from", "Нет полной точки начала или полученного положения.", "Задайте from {x,y} либо получите донесение. Начальная позиция используется только при подготовке введённой машины.", "route");
        bool hasPoint = Value(args, "to", out var target), hasCell = Value(args, "cell", out var address);
        if (hasPoint == hasCell) return Error("destination_required", "to", "Нужно ровно одно назначение: to или cell.", "Задайте точку {x,y} либо квадрат grid.", "route");
        Point to;
        if (hasPoint)
        {
            if (!ReadPoint(target, out to)) return Error("invalid_point", "to", "Не заданы конечные x и y.", "Передайте обе координаты в метрах.", "route");
        }
        else
        {
            if (address.ValueKind != JsonValueKind.String || grid.Find(address.GetString()!) is not { } cell)
                return Error("unknown_cell", "cell", "Квадрат назначения не найден.", "Уточните адрес через grid.", "route");
            to = cell.Center;
        }
        var route = CommandMap.Route(view, vehicle, from, to) with { StartSource = startSource };
        return route.Ok ? TerraToolJson.Success(route) : Error("known_route_unavailable", "route", route.Reason!,
            "Проверьте map, конфигурацию и промежуточные точки. Текущее исполнение подтверждается отдельно.", "route");
    }

    private static object Cover(ActorView view, JsonElement args, bool preparing)
    {
        if (!Vehicle(args, out var vehicle)) return Error("vehicle_required", "vehicle", "Нужна машина.", "Укажите известную собственную машину.", "cover");
        if (!From(view, args, vehicle, preparing, out var from, out var startSource) || !Value(args, "threat", out var threatValue) || !ReadPoint(threatValue, out var threat) ||
            !Number(args, "maxSeconds", out double seconds) || seconds < 0)
            return Error("invalid_cover_parameters", "threat", "Нужны начало, точка threat {x,y} и maxSeconds ≥ 0.", "Проверьте полные метрические координаты и модельные секунды.", "cover");
        if (CommandMap.For(view) is not { } ground || !ground.Contains(from) || !ground.Contains(threat))
            return Error("invalid_point", "threat", "Начало или точка threat за границами карты.", "Уточните метрические границы через grid.", "cover");
        var cover = CommandMap.Cover(view, vehicle, from, threat, seconds);
        if (cover != null) cover = cover with { Route = cover.Route with { StartSource = startSource } };
        return TerraToolJson.Success(new { found = cover != null, cover });
    }

    private static bool Value(JsonElement args, string name, out JsonElement value) =>
        args.TryGetProperty(name, out value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
    private static bool Number(JsonElement value, string name, out double number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) &&
            field.ValueKind == JsonValueKind.Number && field.TryGetDouble(out number) && double.IsFinite(number);
    }
    private static bool ReadPoint(JsonElement value, out Point point)
    {
        point = default;
        if (!Number(value, "x", out double x) || !Number(value, "y", out double y)) return false;
        point = new(x, y);
        return true;
    }
    private static bool Vehicle(JsonElement args, out string vehicle)
    {
        vehicle = "";
        if (!Value(args, "vehicle", out var value) || value.ValueKind != JsonValueKind.String) return false;
        vehicle = value.GetString()!;
        return !string.IsNullOrWhiteSpace(vehicle);
    }
    private static bool From(ActorView view, JsonElement args, string vehicle, bool preparing, out Point from, out string source)
    {
        source = "specified-point";
        if (Value(args, "from", out var value)) return ReadPoint(value, out from);
        if (CommandMap.State(view, vehicle) is { State: var known } state &&
            (known.NavigationAvailable || known.NavigationUs != null))
        {
            from = state.State.Pose.Position;
            source = state.Source;
            return true;
        }
        var profile = view.TravelProfiles.FirstOrDefault(p => p.Vehicle == vehicle);
        if (preparing && profile is { InitiallyDeployed: true, InitialPosition: { } start })
        {
            from = start;
            source = "initial-deployment";
            return true;
        }
        from = default;
        return false;
    }
    private static object Error(string code, string field, string message, string suggestion, string help) =>
        TerraToolJson.Error(code, field, message, suggestion, $"help({help})");
}
