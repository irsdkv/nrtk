namespace Nrtk;

internal static partial class EquipmentGuide
{
    // Equipment identity is separate from scoring, assigned duties and orders.
    // A supplied assessment describes this placement's local startup conditions;
    // without it the paragraph describes the build, not live battlefield state.
    public static string PreparationUse(Build build, WorkshopAssessment? local = null)
    {
        bool startup = local != null;
        var equipment = local ?? WorkshopAssessment.Inspect(build);
        if (equipment.Problem != null)
            return "Незавершённая сборка. Её оборудование пока нельзя проверить. Исправьте указанную причину в конструкторе.";

        var drawing = MapDrawing.From(build);
        var kinds = drawing.PayloadKinds;
        bool Has(MapPayloadKind kind) => (kinds & kind) != 0;
        var sensors = build.Sensors.Where(s => drawing.Channels.Contains(s.Channel) &&
            drawing.Parts.Any(p => p.Id == build.SensorPart(s) && p.Functions.Contains(FunctionKind.Camera) &&
                !InCargo(drawing, p) && !p.Towed)).ToArray();
        var tools = BriefTools(drawing);
        bool cradle = equipment.Design.Parts.Any(p => p.Profile.LaunchCradle && equipment.Design.Installed(p.Id));
        if (cradle) tools.Add("креплением для малого аппарата");
        string identity = BriefPlatform(drawing) + (tools.Count > 0 ? " с " + JoinTools(tools) : "") + ".";
        List<string> text = [identity];

        if (Has(MapPayloadKind.SingleUse)) text.Add("Применение заряда расходует весь аппарат.");
        else if (Has(MapPayloadKind.Drop)) text.Add(drawing.Wing && !drawing.Hover
            ? "Перевозит и сбрасывает отдельные заряды. Для сброса нужна посадка."
            : drawing.Hover ? "Перевозит отдельные заряды и может сбрасывать их с зависания."
            : "Перевозит и сбрасывает отдельные заряды. Для сброса нужно остановиться.");
        else if (Has(MapPayloadKind.Clearance)) text.Add("Расчищает препятствия рядом с машиной.");
        else if (Has(MapPayloadKind.Light)) text.Add("Осветительный заряд на время помогает обычным камерам видеть участок.");
        else if (Has(MapPayloadKind.Obscurant)) text.Add("Завеса на время ухудшает видимость на выбранном участке.");
        else if (Has(MapPayloadKind.Area)) text.Add("Поддерживает отряд зарядами, действующими по площади.");
        else if (Has(MapPayloadKind.Point)) text.Add("Подходит для точечной огневой поддержки отряда.");
        else if (cradle) text.Add("Для запуска нужны отдельный аппарат и его крепление в плане боя.");
        else if (drawing.RemoteParts.Length > 0) text.Add("Можно разворачивать и переключать выносные узлы связи.");
        else if (drawing.Parts.Any(p => p.Cargo && (OnBoard(drawing, p) || p.Towed)))
            text.Add("Перевозит включённый в сборку груз. Сам по себе груз не пополняет запасы отряда.");
        else if (sensors.Length > 0) text.Add(BriefObservation(sensors, drawing));
        else if (drawing.Parts.Any(p => p.Installed && p.Suppression)) { }
        else if (Equipped(drawing, FunctionKind.Radio))
            text.Add("Обменивается сообщениями через настроенные соединения. Для ретрансляции нужна настройка сети в плане боя.");
        else if (Equipped(drawing, FunctionKind.Drive))
            text.Add(drawing.Hover || drawing.Wing ? "Можно перемещать по воздуху и оснащать под свою задачу." :
                "Можно перемещать по карте и оснащать под свою задачу.");
        else text.Add("На платформе можно собирать оборудование под свою задачу.");

        string purpose = text.Count > 1 ? text[1] : "";
        if (kinds != MapPayloadKind.None && sensors.Any(s => s.Channel == SensorChannel.Heat))
            text.Add("Тепловизор помогает находить цели при слабом свете.");

        string? unavailable = BriefUnavailable(equipment, drawing, startup);
        string? suppression = drawing.Parts.Any(p => p.Installed && p.Suppression) ? BriefSuppression(equipment) : null;
        if (unavailable != null) text.Add(unavailable);
        if (suppression != null) text.Add(suppression);
        else if (unavailable == null && kinds != MapPayloadKind.None && !Has(MapPayloadKind.SingleUse | MapPayloadKind.Drop))
            text.Add("Запас зарядов расходуется при применении.");
        else if (unavailable == null && kinds == MapPayloadKind.None && sensors.Length > 0 && !cradle &&
            !drawing.Parts.Any(p => p.Cargo && (OnBoard(drawing, p) || p.Towed)) && drawing.RemoteParts.Length == 0 &&
            !sensors.Any(s => s.Channel is SensorChannel.Radio or SensorChannel.Sound or SensorChannel.Vibration))
            text.Add("Для передачи находок отряду нужны связь и настроенный поток или доклад.");
        string paragraph = string.Join(" ", text);
        if (paragraph.Length <= 260 || tools.Count <= 3) return paragraph;

        // Many channels can share a single edited sensor. Keep the primary card
        // useful without turning it into the complete catalogue inventory.
        string concise = BriefPlatform(drawing) + " с " + JoinTools(BriefTools(drawing, compact: true)) + ".";
        return string.Join(" ", new[] { concise, purpose, unavailable, suppression }.Where(s => !string.IsNullOrEmpty(s)));
    }

    private static bool Equipped(MapDrawing drawing, FunctionKind kind) =>
        drawing.Parts.Any(p => p.Installed && p.Functions.Contains(kind));

    private static string BriefPlatform(MapDrawing drawing)
    {
        bool combat = (drawing.PayloadKinds & (MapPayloadKind.Point | MapPayloadKind.Area)) != 0;
        bool engineer = (drawing.PayloadKinds & MapPayloadKind.Clearance) != 0;
        if (drawing.Hover || drawing.Wing)
        {
            string aircraft = drawing.Hover && drawing.Wing ? "самолёт вертикального взлёта" : drawing.Wing ? "самолёт" :
                drawing.Appearance?.Frame == FrameKind.Helicopter ? "вертолёт" : "коптер";
            string airRole = combat ? "Боевой " : drawing.Parts.Any(p => p.Cargo && OnBoard(drawing, p)) ? "Грузовой " :
                drawing.Channels.Length > 0 ? "Разведывательный " : "";
            return airRole.Length > 0 ? airRole + aircraft : char.ToUpperInvariant(aircraft[0]) + aircraft[1..];
        }
        if (!Equipped(drawing, FunctionKind.Drive))
            return drawing.Channels.Length > 0 ? "Неподвижный пост" : "Стационарная установка";
        string platform = drawing.Appearance?.Frame switch
        {
            FrameKind.Wheels => "Колёсная", FrameKind.Tracks => "Гусеничная",
            FrameKind.Legs => drawing.Appearance.Count == 4 ? "Четвероногая" : "Шагающая", _ => "Наземная"
        };
        string role = combat ? "боевая машина" : engineer ? "инженерная машина" :
            drawing.Parts.Any(p => p.Cargo && (OnBoard(drawing, p) || p.Towed)) ? "грузовая машина" :
            drawing.Channels.Length > 0 ? "разведывательная машина" : "платформа";
        return platform + " " + role;
    }

    private static List<string> BriefTools(MapDrawing drawing, bool compact = false)
    {
        var kinds = drawing.PayloadKinds;
        List<string> tools = [];
        if ((kinds & MapPayloadKind.SingleUse) != 0) tools.Add("одноразовым зарядом");
        else if ((kinds & MapPayloadKind.Drop) != 0) tools.Add("зарядами для сброса");
        else if ((kinds & MapPayloadKind.Clearance) != 0) tools.Add("инструментом для расчистки");
        else if ((kinds & (MapPayloadKind.Point | MapPayloadKind.Area)) != 0) tools.Add("орудием");
        if ((kinds & MapPayloadKind.Light) != 0 && (!compact || tools.Count == 0)) tools.Add("осветительным зарядом");
        if ((kinds & MapPayloadKind.Obscurant) != 0 && (!compact || tools.Count == 0)) tools.Add("зарядом завесы");
        IEnumerable<SensorChannel> channels = drawing.Channels.Distinct();
        if (compact) channels = channels.OrderBy(c => c switch
        {
            SensorChannel.Radio => kinds == MapPayloadKind.None ? 0 : 3,
            SensorChannel.Heat => 1, SensorChannel.Visual => 2, SensorChannel.Radar => 4,
            _ => 5 + (int)c
        }).Take(3 - tools.Count);
        foreach (var channel in channels)
            tools.Add(channel switch
            {
                SensorChannel.Visual => "камерой", SensorChannel.Heat => "тепловизором",
                SensorChannel.Radar => "радаром", SensorChannel.Lidar => "лидаром",
                SensorChannel.Rangefinder => "дальномером", SensorChannel.Radio => "радиоприёмником",
                SensorChannel.Sound => "микрофонами", SensorChannel.Vibration => "датчиком вибрации",
                _ => throw new ArgumentOutOfRangeException(nameof(channel))
            });
        if ((!compact || tools.Count < 3) && drawing.Parts.Any(p => p.Installed && p.Suppression)) tools.Add("подавителем");
        if ((!compact || tools.Count < 3) && drawing.RemoteParts.Length > 0 && Equipped(drawing, FunctionKind.Controller)) tools.Add("выносными узлами связи");
        if ((!compact || tools.Count < 3) && drawing.Parts.Any(p => p.Cargo && p.Towed)) tools.Add("прицепом");
        else if ((!compact || tools.Count < 3) && (kinds & MapPayloadKind.Drop) == 0 && drawing.Parts.Any(p => p.Cargo && OnBoard(drawing, p))) tools.Add("грузом");
        if (tools.Count == 0 && Equipped(drawing, FunctionKind.Radio)) tools.Add("радиостанцией");
        return tools;
    }

    private static string JoinTools(IEnumerable<string> source)
    {
        var tools = source.Distinct().ToArray();
        return tools.Length < 2 ? string.Join("", tools) : string.Join(", ", tools[..^1]) + " и " + tools[^1];
    }

    private static bool OnBoard(MapDrawing drawing, MapPart part)
    {
        if (part.Towed) return false;
        for (int depth = 0; depth < drawing.Parts.Length; depth++)
        {
            if (part.Parent == null) return part.Id == drawing.Parts.First(p => p.Kind == PartKind.Platform).Id;
            part = drawing.Parts.First(p => p.Id == part.Parent);
        }
        return false;
    }

    private static bool InCargo(MapDrawing drawing, MapPart part)
    {
        for (int depth = 0; depth < drawing.Parts.Length; depth++)
        {
            if (part.Cargo) return true;
            if (part.Parent == null) return false;
            part = drawing.Parts.First(p => p.Id == part.Parent);
        }
        return false;
    }

    private static string BriefObservation(SensorProfile[] sensors, MapDrawing drawing)
    {
        bool Has(SensorChannel channel) => sensors.Any(s => s.Channel == channel);
        if (Has(SensorChannel.Radio))
            return RadioMode(sensors.First(s => s.Channel == SensorChannel.Radio)) switch
            {
                RadioFix.None => "Замечает передачи поблизости, но не показывает направление или координаты источника.",
                RadioFix.Bearing => "Подсказывает направление на передатчик. " + (Has(SensorChannel.Visual)
                    ? "Уточните его положение камерой." : "Для поиска самого объекта нужен другой наблюдатель."),
                _ => "Помогает найти примерный район работающего передатчика. " + (Has(SensorChannel.Visual)
                    ? "Осмотрите источник камерой." : "Для осмотра источника нужен другой наблюдатель.")
            };
        if (drawing.Hover && drawing.Wing) return "Можно осмотреть участок с зависания, а затем продолжить полёт на крыле.";
        if (drawing.Hover) return "Может зависнуть над участком для наблюдения.";
        if (drawing.Wing) return "Подходит для облёта участка, но не может зависнуть.";
        if (Has(SensorChannel.Heat) || Has(SensorChannel.Radar) || Has(SensorChannel.Lidar))
            return "Помогает находить цели при слабом свете.";
        if (Has(SensorChannel.Visual)) return "Помогает осмотреть участок, пока хватает света и видимости.";
        if (Has(SensorChannel.Sound)) return sensors.Any(s => s.Channel == SensorChannel.Sound && s.BearingOnly)
            ? "Подсказывает направление на звук. Для осмотра его источника нужен другой наблюдатель."
            : "Помогает замечать источники звука. Для их осмотра нужен другой наблюдатель.";
        if (Has(SensorChannel.Vibration)) return "Помогает замечать источники вибрации. Для их осмотра нужен другой наблюдатель.";
        return "Позволяет оценить расстояние до замеченного объекта.";
    }

    private static string? BriefUnavailable(WorkshopAssessment equipment, MapDrawing drawing, bool startup)
    {
        string prefix = startup ? "На старте " : "В этой сборке ";
        if (drawing.PayloadKinds != MapPayloadKind.None && !Ready(equipment, FunctionKind.Payload))
            return equipment.Functions.Where(f => f.Function == FunctionKind.Payload).All(f => f.Charges == 0)
                ? prefix + "нет зарядов." : prefix + "применение оборудования недоступно.";
        if (drawing.Channels.Length > 0 && !Ready(equipment, FunctionKind.Camera)) return prefix + "наблюдение недоступно.";
        if (Equipped(drawing, FunctionKind.Drive) && !Ready(equipment, FunctionKind.Drive))
            return prefix + (drawing.Hover || drawing.Wing ? "полёт недоступен." : "движение недоступно.");
        return null;
    }

    private static string BriefSuppression(WorkshopAssessment equipment)
    {
        var parts = equipment.Design.Parts.Where(p => p.Profile.Suppression != null && equipment.Design.Installed(p.Id)).ToArray();
        if (parts.All(p => !equipment.Supplied.Contains(p.Id))) return "Подавитель без питания и пока не создаёт помех.";
        if (parts.Any(p => p.Profile.Suppression!.Link)) return "Подавитель может мешать радиосвязи поблизости, в том числе своей.";
        if (parts.Any(p => p.Profile.Suppression!.Navigation)) return "Подавитель может мешать радионавигации поблизости, в том числе своей.";
        return "Подавитель может затруднять работу радиоприёмников поблизости, в том числе своих.";
    }
}
