namespace Nrtk;

// Player copy belongs to the selection UI. Assess the actual build: an origin or a
// silhouette survives editing and cannot establish which tools still work.
internal static partial class EquipmentGuide
{
    public static string Describe(Build build, EquipmentSource source)
    {
        if (source == EquipmentSource.Field && build.Origin is { } origin &&
            FieldCatalog.Find(origin.BuildId, origin.Version) is { } preset)
            return string.Join(" ", new[] { Family(preset), Role(preset), Variant(preset), AirUse(preset) }
                .Where(s => s.Length > 0));

        var assessment = WorkshopAssessment.Inspect(build);
        if (assessment.Problem != null)
            return "Сборка ещё не завершена. Её возможности пока нельзя проверить. Откройте конструктор и исправьте указанную ниже причину, прежде чем выбирать её для боя.";

        string intro = source == EquipmentSource.Example ? Example(build) :
            build.Flight != null ? "Воздушная сборка из вашей мастерской." :
            build.Design.Owner(FunctionKind.Drive) != null ? "Наземная машина из вашей мастерской." : "Стационарная сборка из вашей мастерской.";
        string useful = CurrentUse(build, assessment);
        bool limited = assessment.Functions.Any(f => f.Problem != null);
        string ending = limited ? " Часть оборудования не работает. Причины перечислены ниже." :
            source == EquipmentSource.Draft ? " Для назначения этого черновика сохраните версию." : "";
        return intro + " " + useful + ending;
    }

    public static string[] Capabilities(Build build) => Capabilities(build, WorkshopAssessment.Inspect(build));

    public static string? StartupConsequence(Build build, PlacementAssessment assessment)
    {
        if (assessment.GoalFunction is not { } function || assessment.GoalAvailableAtStart == null) return null;
        var part = build.Design.Owner(function);
        if (part == null && assessment.GoalAvailableAtStart == false)
        {
            string missing = function switch
            {
                FunctionKind.Payload => "орудия", FunctionKind.Drive => "привода",
                FunctionKind.Camera => "датчика наблюдения", FunctionKind.Radio => "радиостанции",
                FunctionKind.Controller => "контроллера", _ => "нужного устройства"
            };
            return $"В этой сборке нет {missing}. На старте она не готова к цели.";
        }
        string name = part?.Profile.Name ?? "Устройство";
        return assessment.GoalAvailableAtStart == false
            ? $"Для зачёта нужен рабочий инструмент «{name}». На старте он недоступен."
            : $"На старте работает «{name}». Готовность оценена предварительно.";
    }

    public static string? GoalRequirement(Build build, PlacementAssessment assessment)
    {
        if (assessment.GoalFunction is not { } function) return null;
        if (build.Design.Owner(function) is { } part) return $"Для зачёта должен работать «{part.Profile.Name}».";
        return function switch
        {
            FunctionKind.Payload => "Для зачёта нужно исправное орудие с зарядом.",
            FunctionKind.Drive => "Для зачёта нужен рабочий привод.",
            FunctionKind.Camera => "Для зачёта нужен рабочий датчик наблюдения.",
            FunctionKind.Radio => "Для зачёта нужна рабочая радиостанция.",
            FunctionKind.Controller => "Для зачёта нужен рабочий контроллер.",
            _ => null
        };
    }

    public static string? StartupSummary(string? startup) => startup?.Replace("Ход ", "Привод ", StringComparison.Ordinal);

    private static bool Ready(WorkshopAssessment assessment, FunctionKind kind) =>
        assessment.Functions.Any(f => f.Function == kind && f.Problem == null);

    private static string[] Capabilities(Build build, WorkshopAssessment assessment)
    {
        if (assessment.Problem != null) return [];
        List<string> result = [];
        if (Ready(assessment, FunctionKind.Drive)) result.Add(build.Flight != null ? "полёт" : "ход по земле");
        foreach (var sensor in build.Sensors.Where(s => assessment.Functions.Any(f =>
                     f.Function == FunctionKind.Camera && f.Part == build.SensorPart(s) && f.Problem == null)))
            result.Add(SensorName(sensor));
        foreach (var load in build.PayloadOptions().Where(p => assessment.Functions.Any(f =>
                     f.Function == FunctionKind.Payload && f.Part == p.Part && f.Load == p.Effect.Load.Name &&
                     f.Problem == null && f.Charges > 0)))
        {
            if (load.Effect.Impact.Zone is { } zone)
            {
                if (zone.Light > 0) result.Add("временное освещение");
                if (zone.Visibility < 1) result.Add("временная завеса");
                continue;
            }
            result.Add(load.Effect.Impact.WorkReachM > 0 ? "расчистка" :
                load.Effect.Delivery.Mode == DeliveryMode.Drop ? "сброс предметов" :
                load.Effect.Delivery.Mode == DeliveryMode.SingleUse ? "одноразовое действие" :
                load.Effect.Impact.RadiusM > 0 ? "действие по площади" : "точечное действие");
        }
        if (build.Design.Parts.Any(p => p.Profile.Suppression != null && build.Design.Installed(p.Id) &&
                assessment.Supplied.Contains(p.Id))) result.Add("помехи радиосвязи");
        if (Ready(assessment, FunctionKind.Radio)) result.Add("радиосвязь");
        if (build.RemoteNodes != null && Ready(assessment, FunctionKind.Controller)) result.Add("выносные узлы");
        if (build.Design.Parts.Any(p => p.Cargo && build.Design.OnBoard(p.Id))) result.Add("перевозка груза");
        return [.. result.Distinct()];
    }

    public static string Changes(Build? before, Build after)
    {
        if (before == null) return "";
        var previous = Capabilities(before);
        var selected = Capabilities(after);
        var gains = selected.Except(previous).ToArray();
        var losses = previous.Except(selected).ToArray();
        List<string> result = [];
        if (gains.Length > 0) result.Add((gains.Length == 1 ? "Добавится " : "Добавятся ") + string.Join(", ", gains) + ".");
        if (losses.Length > 0) result.Add((losses.Length == 1 ? "Исчезнет " : "Исчезнут ") + string.Join(", ", losses) + ".");
        if (result.Count == 0) return "Набор рабочих возможностей сохранится. Сравните запас, обзор и цену ниже.";
        return string.Join(" ", result);
    }

    private static string SensorName(SensorProfile sensor) => sensor.Channel switch
    {
        SensorChannel.Visual => "видеобзор",
        SensorChannel.Heat => "тепловой обзор",
        SensorChannel.Sound => sensor.BearingOnly ? "направление на звук" : "звуковой обзор",
        SensorChannel.Vibration => sensor.BearingOnly ? "направление на вибрацию" : "наблюдение за вибрацией",
        SensorChannel.Radio => RadioMode(sensor) switch
        {
            RadioFix.None => "радиооповещение без направления",
            RadioFix.Bearing => "направление на радиосигнал",
            _ => "оценка района радиосигнала"
        },
        SensorChannel.Radar => "радиолокационный обзор",
        SensorChannel.Rangefinder => "измерение дальности",
        SensorChannel.Lidar => "лидарный обзор",
        _ => throw new ArgumentOutOfRangeException(nameof(sensor))
    };

    private static RadioFix RadioMode(SensorProfile sensor) => sensor.RadioFix ??
        (sensor.BearingOnly ? RadioFix.Bearing : RadioFix.Area);

    private static string Observation(FieldPreset p) => Observation([.. p.Channels.Select(c =>
        new SensorProfile(c, RadioFix: c == SensorChannel.Radio ? p.RadioFix : null,
            BearingOnly: c is SensorChannel.Sound or SensorChannel.Vibration))]);

    private static string Observation(SensorProfile[] sensors)
    {
        if (sensors.Length == 0) return "";
        if (sensors.Length == 1 && sensors[0].Channel == SensorChannel.Radio) return RadioMode(sensors[0]) switch
        {
            RadioFix.None => "Приёмник замечает, что поблизости кто-то вышел в эфир, но не показывает направление или координаты источника.",
            RadioFix.Bearing => "Приёмник подсказывает, с какой стороны работает передатчик. Для поиска самого объекта дополните пост камерой.",
            _ => "Приёмник помогает найти примерный район работающего передатчика. Осмотреть сам объект можно отдельной камерой."
        };
        bool Has(SensorChannel channel) => sensors.Any(s => s.Channel == channel);
        List<string> text = [];
        if (Has(SensorChannel.Visual) && Has(SensorChannel.Heat))
            text.Add("Камера показывает участок, а тепловизор помогает наблюдать при недостатке света.");
        else if (Has(SensorChannel.Visual)) text.Add("Камера помогает осмотреть участок, пока хватает света и видимости.");
        else if (Has(SensorChannel.Heat)) text.Add("Тепловизор помогает наблюдать при недостатке света и показывает тепловые следы вместо обычного видео.");
        if (Has(SensorChannel.Lidar)) text.Add("Лидар помогает замечать объекты и при слабом освещении.");
        if (Has(SensorChannel.Rangefinder)) text.Add("Дальномер помогает оценить расстояние до замеченного объекта.");
        if (Has(SensorChannel.Radar)) text.Add("Радар даёт отдельные наблюдения, но сам излучает заметный радиосигнал.");
        if (Has(SensorChannel.Sound)) text.Add((sensors.Any(s => s.Channel == SensorChannel.Sound && s.BearingOnly)
                ? "Микрофоны подсказывают направление на звук." : "Микрофоны помогают замечать источники звука.") +
            (Has(SensorChannel.Visual) ? "" : " Для осмотра его источника пригодится отдельная камера."));
        if (Has(SensorChannel.Vibration)) text.Add("Датчик замечает вибрацию и помогает искать её источник.");
        if (Has(SensorChannel.Radio))
            text.Add(Observation([sensors.First(s => s.Channel == SensorChannel.Radio)]));
        return string.Join(" ", text);
    }

    private static string Role(FieldPreset p) => p.Kit switch
    {
        KitKind.Cargo => "Можно перевезти контейнер и взять дополнительное оборудование, пока хватает грузоподъёмности и подходящих креплений.",
        KitKind.Rescue => "Подойдёт для перевозки носилок. Здесь они представлены обычным грузом без лечения и отдельной модели раненого.",
        KitKind.Tow => "Можно перевезти прицеп, который уже включён в сборку. Он замедляет машину и не добавляет ей второй грузовой лимит.",
        KitKind.Engineer => $"Можно расчистить препятствие, к которому машина сможет подъехать. Штатного запаса хватит на {Quantity(p.Charges, "рабочий цикл", "рабочих цикла", "рабочих циклов")}.",
        KitKind.Direct when p.SingleUse => "Подойдёт для одного точечного действия. После применения весь аппарат расходуется, поэтому для новой попытки понадобится другой.",
        KitKind.Area when p.SingleUse => "Несёт один заряд с действием по площади. Применение расходует весь аппарат.",
        KitKind.Direct => $"Подойдёт для точечной поддержки своих машин. На борту {Quantity(p.Charges, "заряд", "заряда", "зарядов")}. " + Observation(p),
        KitKind.Area => $"Поддерживает свои машины зарядами, которые действуют по площади. На борту их {p.Charges}, а точечной станции в этой версии нет.",
        KitKind.Drop => $"Можно перевезти и сбросить {Quantity(p.Charges, "отдельный предмет", "отдельных предмета", "отдельных предметов")}. После отделения они освобождают место на борту.",
        KitKind.Carrier => "Можно перевезти малый аппарат на отделяемом креплении. Сам аппарат нужно выбрать и разместить отдельно. Узел связи пригодится для настроенной в сценарии сети.",
        KitKind.Relay => "Помогает передавать сообщения через промежуточный узел. Чтобы он заработал в сети, настройте в сценарии соединения и ретрансляцию.",
        KitKind.Jammer => "Может мешать игровой радиосвязи вокруг себя. Добавьте отдельный детектор, если нужно ещё и замечать передачи.",
        KitKind.Combined => Observation(p) + " Может также мешать радиосвязи вокруг себя. Наблюдение и помехи расходуют общую батарею.",
        _ => Observation(p)
    };

    private static string Quantity(int count, string one, string few, string many) =>
        $"{count} " + (count % 100 is >= 11 and <= 14 ? many : (count % 10) switch { 1 => one, >= 2 and <= 4 => few, _ => many });

    private static string AirUse(FieldPreset p) => p.Kit == KitKind.Scout ? p.Frame switch
    {
        FrameKind.Wing => "Удобен для облёта участка, но зависнуть над одной точкой не сможет.",
        FrameKind.Vtol => "Можно зависнуть для осмотра участка, а затем продолжить путь на крыле.",
        FrameKind.Copter or FrameKind.Helicopter => "Может наблюдать с воздуха, оставаясь над выбранной точкой.",
        _ => ""
    } : "";

    private static string CurrentUse(Build build, WorkshopAssessment assessment)
    {
        List<string> text = [];
        var sensors = build.Sensors.Where(s => assessment.Functions.Any(f => f.Function == FunctionKind.Camera &&
            f.Part == build.SensorPart(s) && f.Problem == null)).ToArray();
        if (sensors.Length > 0) text.Add(Observation(sensors));
        var abilities = Capabilities(build, assessment);
        if (sensors.Length == 0 && (abilities.Contains("полёт") || abilities.Contains("ход по земле")))
            text.Insert(0, (build.Flight != null ? "Может летать" : "Может ездить") + ", но рабочий обзор сейчас недоступен.");
        if (abilities.Contains("точечное действие")) text.Add("Рабочая станция позволяет поддержать свои машины точечными зарядами.");
        if (abilities.Contains("действие по площади")) text.Add("Заряды действуют по площади и расходуются при каждом применении.");
        if (abilities.Contains("одноразовое действие")) text.Add("Применение заряда расходует весь аппарат.");
        if (abilities.Contains("сброс предметов")) text.Add("Перевозимые предметы можно сбрасывать с крепления.");
        if (abilities.Contains("расчистка")) text.Add("Рабочий инструмент позволяет расчищать препятствия рядом с машиной.");
        if (abilities.Contains("временное освещение")) text.Add("Осветительный заряд на время помогает камерам видеть участок.");
        if (abilities.Contains("временная завеса")) text.Add("Можно на время ухудшить видимость на выбранном участке.");
        if (abilities.Contains("помехи радиосвязи")) text.Add("Работающий подавитель мешает радиосвязи поблизости.");
        if (abilities.Contains("перевозка груза")) text.Add("На борту есть груз для перевозки.");
        if (abilities.Contains("выносные узлы")) text.Add("Можно работать с конечным комплектом выносных узлов связи.");
        if (text.Count == 0 && abilities.Contains("радиосвязь"))
            text.Add("Радиостанция готова к обмену сообщениями через настроенные соединения сценария.");
        if (text.Count == 0) text.Add(abilities.Contains("ход по земле") || abilities.Contains("полёт")
            ? "Её можно перемещать по карте, но готовых инструментов для других задач пока нет."
            : "Готовых к работе инструментов пока нет.");
        return string.Join(" ", text);
    }

    private static string Variant(FieldPreset p)
    {
        string exact = VariantNote(p.Name);
        if (exact.Length > 0) return exact;
        var peers = FieldCatalog.All.Where(s => s.SourceId == p.SourceId && s.Name != p.Name &&
            s.Kit == p.Kit && s.Channels.SequenceEqual(p.Channels)).ToArray();
        if (peers.Length == 0) return "";
        // Compare only otherwise similar tools. Do not turn a different loadout
        // into a universally better or worse machine.
        var other = peers.OrderBy(s => Math.Abs(s.MassKg - p.MassKg)).First();
        string name = other.Variant ?? other.Name;
        if (p.Minutes > other.Minutes && p.RangeM < other.RangeM)
            return $"По сравнению с «{name}» дольше работает, но видит на меньшее расстояние.";
        if (p.Minutes < other.Minutes && p.RangeM > other.RangeM)
            return $"По сравнению с «{name}» видит дальше, но раньше потребует пополнения энергии.";
        if (p.Charges > other.Charges && p.SpeedMps < other.SpeedMps)
            return $"По сравнению с «{name}» несёт больше зарядов, но движется медленнее.";
        if (p.CapacityKg > other.CapacityKg && p.SpeedMps < other.SpeedMps)
            return $"По сравнению с «{name}» берёт больше груза, но уступает в скорости.";
        if (p.MassKg < other.MassKg && p.Minutes < other.Minutes)
            return $"Легче варианта «{name}», зато штатный запас энергии рассчитан на меньшее время.";
        if (p.Minutes != other.Minutes)
            return $"Штатный запас рассчитан на {p.Minutes} мин работы, а у варианта «{name}» — на {other.Minutes} мин.";
        return "";
    }

    private static string Example(Build build) => build.Id switch
    {
        "Гранит" when build.Version == 2 => "Учебная наземная машина для знакомства с перевозкой и подвижными креплениями.",
        "Гранит" => "Простая наземная машина для первого боя и знакомства с основными командами.",
        "Гранит Смена" => "Учебная машина для сценария с работой смен и пополнением ресурсов.",
        "Сокол" => "Учебный коптер, на котором можно сравнить разные способы наблюдения в одном вылете.",
        "Ласточка" => "Учебный самолёт с вертикальным взлётом. Можно осмотреть участок с места, а затем продолжить полёт на крыле.",
        "Свет" => "Неподвижная осветительная установка для наблюдения в темноте.",
        "Детектор шума" => "Слушающий пост для наблюдения за участком без активного радара.",
        "Автономная камера" => "Неподвижный наблюдательный пост, который можно поставить на выбранном участке.",
        "Выносные узлы" => "Учебный комплект связи на проводах. Попробуйте сменить выбранный узел или развернуть запасной.",
        "Ретранслятор" => "Стационарный узел для передачи сообщений через промежуточный пост. Ретрансляцию нужно настроить в сценарии.",
        "Сканер" => "Учебный радиоприёмник для поиска работающих передатчиков.",
        "Подавитель" => "Стационарная установка для опытов с помехами связи.",
        _ => "Готовая игровая сборка для пробного боя."
    };
}
