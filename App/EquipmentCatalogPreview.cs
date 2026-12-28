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

    private int ComparisonActions(EquipmentFamily family, Build build, bool comparing, int top)
    {
        bool narrow = !comparing && family.Variants.Length > 1;
        var series = string.IsNullOrWhiteSpace(search.Text) ? null : Results(Field, "").FirstOrDefault(f =>
            f.Variants.Length > family.Variants.Length && f.Variants.Any(v => ReferenceEquals(v, build)));
        if (narrow)
        {
            string caption = series == null ? $"Сравнить варианты  ·  {family.Variants.Length}   ›" :
                $"Сравнить · {family.Variants.Length}";
            Place(details, ActionButton(caption, () => Compare(family, build), White, Teal),
                20, top, series == null ? 296 : 144, 32).Name = "CompareVariants";
        }
        if (series != null)
        {
            void Expand()
            {
                int offset = details.GetNode<ScrollContainer>("Narrative").ScrollVertical;
                var originalChoice = explicitChoice;
                void Return(Build current)
                {
                    if (!family.Variants.Any(v => ReferenceEquals(v, current)))
                    {
                        current = build;
                        explicitChoice = originalChoice;
                    }
                    if (comparing) Compare(family, current, offset: offset);
                    else Cards(current, offset);
                }
                Compare(series, build, returnToMatches: Return);
            }
            var button = ActionButton((narrow ? "Вся серия" : "Сравнить серию") + $" · {series.Variants.Length}", Expand, White, Teal);
            button.TooltipText = "Сравнить серию без текста поиска. Остальные фильтры сохранятся.";
            Place(details, button, narrow ? 170 : 20, top, narrow ? 146 : 296, 32).Name = "CompareSeries";
        }
        return narrow || series != null ? top + 36 : top;
    }

    private void Preview(EquipmentFamily family, Build build, bool comparing, long? price, int offset = 0)
    {
        bool field = family.Source == Field, draft = family.Source == Draft;
        var placement = draft ? null : target?.Assess(build);
        ClearPreview(placement);
        var basis = build.Origin;
        string title = field ? basis!.Original : build.Id;
        string shelf = Library(family.Source).ToUpperInvariant();
        if (placement != null && !field) shelf += $" · ВЕРСИЯ {build.Version}";
        Line(details, shelf, 20, 13, field ? 128 : 296, 26, 13, Muted, true);
        int width = field ? 190 : 296;
        int size = title.Length > 18 ? 21 : 27;
        if (Display.GetStringSize(title, fontSize: size).X > width) size = 17;
        var heading = Line(details, title, 20, 35, width, field ? 74 : 44, size, Ink);
        heading.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        heading.AddThemeFontOverride("font", Display);
        heading.TooltipText = title;
        heading.MouseFilter = MouseFilterEnum.Pass;
        var stats = field ? new Specs(build) : null;
        int top = field ? 116 : 226;
        if (field) Place(details, MachinePortrait.Create(build), 216, 36, 100, 74);
        else Place(details, MachinePortrait.Create(build), 20, 80, 296, 140);
        if (stats != null)
        {
            top = ComparisonActions(family, build, comparing, top);
            Line(details, $"Штатная цена · {price} кр.", 148, 13, 168, 26, 13, Teal, true)
                .HorizontalAlignment = HorizontalAlignment.Right;
            string identity = $"{build.Id} · в. {build.Version}";
            int height = Bold.GetStringSize(identity, fontSize: 15).X > 296 ? 44 : 22;
            Line(details, identity, 20, top, 296, height, 15, Ink, true).AutowrapMode = TextServer.AutowrapMode.WordSmart;
            top += height;
            Line(details, basis!.Variant ?? basis.Role, 20, top, 296, 22, 15, Teal, true);
            top = Summary(stats, top + 22);
        }

        string? rejection = draft ? "Для назначения сохраните версию в конструкторе." : placement?.Rejection;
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
            Name = "Narrative", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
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

        if (placement?.Startup is { } startup) Note($"На старте · {startup}", true);
        if (placement?.Warnings.FirstOrDefault() is { } warning) Note(warning, false, Rust);
        if (stats != null)
        {
            var p = stats.Preset;
            if (stats.Trailer != null)
                Note($"Прицеп идёт отдельно и увеличивает сопротивление. Лимит {p.CapacityKg:g} кг относится к платформе. У прицепа нет отдельной грузоподъёмности.", true);
            else if (p.CapacityKg > 0)
                Note($"Машина с оборудованием {p.MassKg:g} кг · груз на борту {Math.Max(0, build.Design.MassKg(build.Design.Root.Id) - p.MassKg):0.###} кг.");
            if (p.Variant != null) Note(p.Role, true);
            if (stats.Observation is { } range)
                Note((p.Domain == FieldDomain.Device ? "Каналы · " : $"Обзор до {range} м · ") + string.Join(", ", p.Channels.Select(Channel)));
            if (p.SingleUse) Note("Одноразовый носитель");
            else if (p.Kit == KitKind.Drop) Note($"Предметов для сброса · {p.Charges}");
            else if (p.Charges > 0) Note($"Зарядов по штату · {p.Charges}");
            if (p.Domain != FieldDomain.Device && stats.Suppression is { } suppression) Note($"Подавление до {suppression} м");
            RuleLine();
            Note("Основа игрового варианта", true);
            Note(p.Basis);
            if (stats.Speed != null)
            {
                string mode = build.Flight?.Wing != null ? " на крыле" : "";
                string load = p.CapacityKg > 0 ? "штатной и полной загрузки" : "штатной сборки";
                Note($"Предел скорости{mode} указан для {load}. На движение влияют условия и доступная мощность.", false, Muted);
            }
            string duty = build.Flight != null ? "в экономичном режиме" :
                stats.Speed == null ? "на месте" : "на ровном участке";
            Note($"Штатный ресурс · {p.Minutes} мин {duty}. Нагрузка и работа оборудования меняют расход энергии.", false, Muted);
            if (p.CapacityKg > 0)
                Note("Оборудование и груз уже учтены. Для модуля нужно подходящее крепление. Для снабжения проверьте маршрут и условия передачи. Аппарат на борту и запасы в пути тоже занимают часть лимита.", false, Muted);
        }
        else
        {
            var design = build.Design;
            string version = draft ? "Черновик" : $"Версия {build.Version}";
            Note(placement == null ? $"{version} · {Purpose(build)}" : Purpose(build), true);
            if (price.HasValue) Note($"Штатная цена · {price} кр.", true, Teal);
            else Note("Цена появится в каталоге после сохранения версии в конструкторе.", false, Muted);
            if (basis != null) Note($"Основа · {basis.Caption} · в. {basis.Version} · {basis.Country}", false, Muted);
            Note($"Масса машины {design.MassKg(design.Root.Id):0.##} кг · свободно {design.CapacityKg - design.LoadKg:0.##} кг");
            var loose = design.Parts.Where(p => p.Parent == null && p != design.Root).ToArray();
            foreach (var part in loose)
            {
                Note($"Вне машины · {WorkshopNames.Part(design, part.Id)} · {design.MassKg(part.Id):0.##} кг", true, Rust);
                if (part.Profile.Kind != PartKind.Generator) continue;
                int wires = design.Connections.Count(c => c.Service == Service.Power && c.From == part.Id);
                Note(wires == 0 ? "Выход не подключён" : $"Выходных проводов · {wires}");
            }
            if (price.HasValue && loose.Length > 0) Note("В цену входят и отдельные узлы.", false, Muted);
            if (heading.GetVisibleLineCount() < heading.GetLineCount()) Note($"Название · {build.Id}");
            RuleLine();
            Note("Установлено", true);
            Note(string.Join(", ", design.Parts.Where(p => design.Installed(p.Id)).Select(p => WorkshopNames.Part(design, p.Id))));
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
                    Note($"Зарядов по штату · {assessment.Functions.Sum(d => (long)d.Charges)}");
            }
        }

        if (!draft)
            Note("В цену входят все узлы сборки и штатный запас топлива и зарядов. В подготовке учитывается запас по сценарию.", false, Muted);

        if (offset > 0) scroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, offset);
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
