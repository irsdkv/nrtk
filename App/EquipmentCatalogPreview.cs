using Godot;
using static Nrtk.AtlasUi;
using static Nrtk.EquipmentSource;

namespace Nrtk;

internal partial class EquipmentCatalog
{
    private static string Purpose(Build b)
    {
        if (b.Flight != null) return "Воздушная машина";
        if (b.Design.Owner(FunctionKind.Drive) != null) return "Наземная машина";
        if (b.Design.Parts.Any(p => p.Profile.Suppression != null)) return "Подавление";
        if (b.RemoteNodes != null) return "Выносные узлы";
        if (b.Design.Owner(FunctionKind.Camera) != null) return "Наблюдение";
        return b.Design.Owner(FunctionKind.Radio) != null ? "Связь" : "Стационарная сборка";
    }

    private void Preview(EquipmentFamily family, Build build, bool comparing, long? price)
    {
        Clear(details);
        bool field = family.Source == Field, draft = family.Source == Draft;
        var basis = build.Origin;
        string title = field ? basis!.Original : build.Id;
        Line(details, Library(family.Source).ToUpperInvariant(), 20, 13, 296, 26, 13, Muted, true);
        var heading = Line(details, title, 20, 39, 296, 40, title.Length > 18 ? 21 : 27, Ink);
        heading.AddThemeFontOverride("font", Display);
        heading.TooltipText = title;
        heading.MouseFilter = MouseFilterEnum.Pass;
        bool choose = family.Variants.Length > 1 && !comparing;
        Place(details, MachinePortrait.Create(build), 20, 80, 296, choose ? 110 : 140);
        if (choose)
            Place(details, ActionButton($"Сравнить варианты  ·  {family.Variants.Length}   ›", () => Compare(family, build), White, Teal),
                20, 195, 296, 34).Name = "CompareVariants";

        int top = choose ? 236 : 226;
        string? rejection = draft ? "Для назначения сохраните версию в конструкторе." : target?.Rejection(build);
        bool second = target != null || prepare != null || draft;
        int bottom = second ? 470 : 522;
        int end = bottom - 10;
        if (!draft && components != null)
        {
            end -= 40;
            Place(details, ActionButton("Комплектующие этой сборки", () => components(build), White, Teal),
                20, end, 296, 34).Name = "BrowseParts";
        }
        var scroll = Place(details, new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        }, 20, top, 309, end - top);
        var text = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        text.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(text);
        void Note(string line, bool strong = false, Color? color = null)
        {
            var label = Text(line, strong ? 16 : 15, color ?? Ink, strong);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            text.AddChild(label);
        }
        void RuleLine() => text.AddChild(new ColorRect { Color = Rule, CustomMinimumSize = new(0, 1) });

        void StandardPrice()
        {
            if (price.HasValue) Note($"Штатная цена · {price} кр.", true, Teal);
            else Note("Цена появится в каталоге после сохранения версии в конструкторе.", false, Muted);
        }

        if (field)
        {
            var preset = FieldCatalog.Find(basis!.BuildId, basis.Version)!;
            Note($"{build.Id} · в. {build.Version}", true);
            Note($"{basis.Country} · {EquipmentIndex.FrameName(preset.Frame)}");
            Note(basis.Variant == null ? basis.Role : $"{basis.Variant} · {basis.Role}", true, Teal);
            StandardPrice();
            Note(basis.Basis);
            RuleLine();
            Note("Игровые характеристики", true);
            Note($"Без груза {preset.MassKg:0.##} кг · запас {preset.Minutes} мин");
            Note($"Груз до {preset.CapacityKg:g} кг" +
                (preset.SpeedMps > 0 ? $" · до {preset.SpeedMps:g} м/с" : " · без хода"));
            if (preset.Channels.Length > 0)
                Note($"Обзор до {preset.RangeM} м · " + string.Join(", ", preset.Channels.Select(Channel)));
            if (preset.Charges > 0) Note($"Зарядов · {preset.Charges}");
            if (build.Design.Parts.FirstOrDefault(p => p.Profile.Suppression != null) is { } suppressor)
                Note($"Подавление до {suppressor.Profile.Suppression!.RadiusM:g} м");
            Note("Значения заданы для игры. Нагрузка и работа оборудования меняют расход энергии.", false, Muted);
        }
        else
        {
            var design = build.Design;
            Note((draft ? "Черновик" : $"Версия {build.Version}") + $" · {Purpose(build)}", true);
            StandardPrice();
            if (basis != null) Note($"Основа · {basis.Caption} · в. {basis.Version} · {basis.Country}", false, Muted);
            Note($"На борту {design.MassKg(design.Root.Id):0.##} кг · свободно {design.CapacityKg - design.LoadKg:0.##} кг");
            RuleLine();
            Note("Установлено", true);
            Note(string.Join(", ", design.Parts.Where(p => design.Installed(p.Id)).Select(p => WorkshopNames.Part(design, p.Id))));
            var loose = design.Parts.Where(p => p.Parent == null && p != design.Root).ToArray();
            if (loose.Length != 0) Note("Рядом · " + string.Join(", ", loose.Select(p => WorkshopNames.Part(design, p.Id))), true, Rust);
            if (!draft)
            {
                var assessment = WorkshopAssessment.Inspect(build);
                foreach (var device in assessment.Functions)
                    if (device.Problem != null) Note($"{WorkshopNames.Part(design, device.Part)} · {device.Problem}", false, Rust);
                var channels = build.Sensors.Where(s => assessment.Functions.Any(d =>
                    d.Function == FunctionKind.Camera && d.Part == build.SensorPart(s) && d.Problem == null))
                    .Select(s => Channel(s.Channel)).Distinct().ToArray();
                if (channels.Length > 0) Note("Рабочие каналы · " + string.Join(", ", channels));
                if (assessment.Functions.Any(d => d.Function == FunctionKind.Payload))
                    Note($"Зарядов · {assessment.Functions.Sum(d => (long)d.Charges)}");
            }
        }

        if (!draft)
            Note("В цену входят все узлы сборки, в том числе стоящие рядом, и штатный запас топлива и зарядов. В подготовке учитывается запас по сценарию.", false, Muted);

        Place(details, ActionButton("Открыть в конструкторе   →", () => edit(build, draft)),
            20, bottom, 296, 41).Name = "EditBuild";
        if (rejection != null)
        {
            var reason = Text(rejection, 14, Rust, true);
            reason.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            reason.ClipText = true;
            reason.MouseFilter = MouseFilterEnum.Pass;
            reason.TooltipText = rejection;
            Place(details, reason, 20, 515, 296, 61);
        }
        else if (target != null)
        {
            var button = ActionButton($"Назначить · {target.Caption}", () => target.Assign(build));
            button.ClipText = true;
            button.TooltipText = button.Text;
            Place(details, button, 20, 522, 296, 41).Name = "AssignBuild";
        }
        else if (prepare != null)
            Place(details, ActionButton("Подготовить пробный бой   →", () => prepare(build)), 20, 522, 296, 41)
                .Name = "PrepareBuild";
    }

    private static string Channel(SensorChannel channel) => channel switch
    {
        SensorChannel.Visual => "видео", SensorChannel.Heat => "тепло", SensorChannel.Sound => "звук",
        SensorChannel.Vibration => "вибрация", SensorChannel.Radio => "радиоприём", SensorChannel.Radar => "радар",
        SensorChannel.Rangefinder => "дальномер", SensorChannel.Lidar => "лидар",
        _ => throw new ArgumentOutOfRangeException(nameof(channel))
    };
}
