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
            Place(details, ActionButton(caption, () => Compare(family, build), AtlasAction.Secondary),
                20, top, series == null ? 324 : 158, 32).Name = "CompareVariants";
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
            var button = ActionButton((narrow ? "Вся серия" : "Сравнить серию") + $" · {series.Variants.Length}", Expand, AtlasAction.Secondary);
            button.TooltipText = "Сравнить серию без текста поиска. Остальные фильтры сохранятся.";
            Place(details, button, narrow ? 186 : 20, top, narrow ? 158 : 324, 32).Name = "CompareSeries";
        }
        return narrow || series != null ? top + 36 : top;
    }

    private void Preview(EquipmentFamily family, Build build, bool comparing, long? price, int offset = 0)
    {
        bool field = family.Source == Field, draft = family.Source == Draft;
        var placement = draft ? null : target?.Assess(build);
        ClearPreview(placement);
        var plan = placement?.Result;
        bool same = plan != null && ReferenceEquals(build, target!.Current);
        List<string> notes = [];
        var basis = build.Origin;
        string title = field && basis!.BuildId == build.Id ? basis.Name : build.Id;
        string shelf = field ? "ИГРОВОЙ АНАЛОГ" : Library(family.Source).ToUpperInvariant();
        var stats = field ? new Specs(build) : null;
        Line(details, shelf, 20, 10, 150, 24, 13, Muted, true);
        string version = draft ? "Черновик" : $"в. {build.Version}";
        string badge = version;
        if (plan != null)
        {
            string quoted = $"Штатно {price} кр. · {version}";
            if (Bold.GetStringSize(quoted, fontSize: 14).X <= 170) badge = quoted;
            else notes.Add($"Штатная цена · {price} кр.");
        }
        Line(details, badge, 174, 10, 170, 24, 14, Muted, true).HorizontalAlignment = HorizontalAlignment.Right;
        Place(details, MachinePortrait.Create(build), 16, 38, 102, 80);
        int size = Display.GetStringSize(title, fontSize: 24).X > 220 ? 18 : 24;
        int height = Display.GetStringSize(title, fontSize: size).X > 220 ? 48 : 32;
        var heading = Line(details, title, 124, 36, 220, height, size, Ink);
        heading.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        heading.AddThemeFontOverride("font", Display);
        string subtitle = field ? basis!.Original + (basis.Variant == null ? "" : $" · {basis.Variant}") : Purpose(build);
        bool longSub = Body.GetStringSize(subtitle, fontSize: 15).X > 220;
        int subHeight = longSub ? 48 : 24;
        var description = Line(details, subtitle, 124, 38 + height, 220, subHeight, 15, Muted);
        description.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        int top = Math.Max(120, 42 + height + subHeight);
        if (plan == null)
        {
            string amount = price.HasValue ? $"Штатная цена · {price} кр." : "Цена не рассчитана";
            Line(details, amount, 20, top, 324, 26, 16, price.HasValue ? Teal : Muted, true);
            top += 30;
        }
        if (stats != null) top = ComparisonActions(family, build, comparing, top);
        if (plan != null) top = AssignmentTable(target!, build, plan, same, top, notes);
        else if (stats != null)
            Summary(stats, (value, bold) =>
            {
                int size = (bold ? Bold : Body).GetStringSize(value, fontSize: 15).X > 324 ? 14 : 15;
                Line(details, value, 20, top, 324, 22, size, bold ? Teal : Ink, bold);
                top += 22;
            });
        if (plan != null || stats != null)
        {
            Place(details, new ColorRect { Color = Rule }, 20, top + 5, 324, 1);
            top += 12;
        }

        string? rejection = draft ? "Для назначения сохраните версию в конструкторе." : placement?.Rejection;
        bool editOnly = same || rejection != null || target == null && prepare == null;
        var browse = draft ? null : components;
        int editTop = editOnly ? 510 : 468;
        int end = browse == null ? editTop : editTop - 42;
        var scroll = Place(details, new ScrollContainer
        {
            Name = "Narrative", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            DrawFocusBorder = true, ScrollHintMode = ScrollContainer.ScrollHintModeEnum.TopAndBottom
        }, 20, top, 334, end - top - 8);
        if (browse != null)
            Place(details, ActionButton("Комплектующие сборки   ›", () => browse(build), AtlasAction.Link),
                20, end, 324, 38).Name = "BrowseParts";
        if (!editOnly)
            Place(details, ActionButton("Открыть в конструкторе   →", () => edit(build, false), AtlasAction.Secondary),
                20, editTop, 324, 42).Name = "EditBuild";

        var ring = AtlasUi.Focus(new("ad5200"));
        ring.SetContentMarginAll(5);
        scroll.AddThemeStyleboxOverride("focus", ring);
        var bar = scroll.GetVScrollBar();
        bar.AccessibilityName = "Подробности сборки";
        bar.FocusMode = FocusModeEnum.All;
        bar.GuiInput += input =>
        {
            if (input is not InputEventKey { Pressed: true } key) return;
            double step = key.Keycode switch
            {
                Key.Pagedown => bar.Page, Key.Pageup => -bar.Page,
                Key.Down => 24, Key.Up => -24, _ => 0
            };
            if (step == 0) return;
            bar.Value += step;
            bar.AcceptEvent();
        };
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

        foreach (var note in notes) Note(note);
        if (target != null && Body.GetStringSize(target.Caption, fontSize: 14).X > 530) Note($"Выбор для «{target.Caption}»", true);
        if (rejection != null && Bold.GetStringSize(rejection, fontSize: 14).X > 630) Note(rejection, true, Rust);
        if (heading.GetVisibleLineCount() < heading.GetLineCount()) Note($"Название · {build.Id}");
        if (placement?.Startup is { } startup) Note($"На старте · {startup}", true);
        if (placement != null)
            foreach (var warning in placement.Warnings) Note(warning, false, Rust);
        if (plan != null)
        {
            if (stats != null) Summary(stats, (value, bold) => Note(value, bold));
            if (target!.Duties != null) Note($"Управление на старте · {target.Duties}");
            Note(target.Vehicle == null ? "До размещения смета учитывает штатный запас топлива и зарядов." :
                "Скорость и обзор указаны для штатной сборки. Цена в плане учитывает запас топлива и зарядов по сценарию.", false, Muted);
        }
        if (stats != null)
        {
            var p = stats.Preset;
            if (stats.Trailer != null)
                Note($"Прицеп идёт отдельно и увеличивает сопротивление. Лимит {p.CapacityKg:g} кг относится к платформе. У прицепа нет отдельной грузоподъёмности.", true);
            else if (p.CapacityKg > 0)
                Note($"Машина с оборудованием {p.MassKg:g} кг · груз на борту {Math.Max(0, build.Design.MassKg(build.Design.Root.Id) - p.MassKg):0.###} кг.");
            Note(p.Role, true);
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
            if (!price.HasValue) Note("Проверьте сборку в конструкторе, чтобы рассчитать цену.", false, Muted);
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

        if (price.HasValue && plan == null)
            Note("В цену входят все узлы сборки и штатный запас топлива и зарядов. В подготовке учитывается запас по сценарию.", false, Muted);

        if (offset > 0) scroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, offset);
        string info = rejection ?? (target == null
            ? prepare != null ? "Сначала выберите сторону. Откроется подготовка без запуска боя." : "Откройте рабочую копию для изменений."
            : target.Vehicle is not { } v ? "Новая машина · оценка до размещения. Сборка попадёт в форму."
            : same ? $"Эта версия уже назначена для «{target.Caption}»."
            : $"{(target.Current == null ? "Не найдена" : "Сейчас")} · {v.BuildId} · в. {v.Version}");
        if (Body.GetStringSize(info, fontSize: 14).X > 630 && rejection == null) Note(info);
        Line(actions, info, 0, 0, 630, 28, 14, rejection == null ? Muted : Rust, rejection != null);
        string prefix = plan != null && !same ? "Выбрано · " : "";
        Line(actions, $"{prefix}{build.Id} · {version}", 0, 28, 630, 27, 15, Ink, true);
        if (editOnly)
            Place(actions, ActionButton("Открыть в конструкторе   →", () => edit(build, draft), AtlasAction.Primary),
                653, 7, 300, 46).Name = "EditBuild";
        else if (target != null)
        {
            string assign = target.Vehicle == null ? "Выбрать для формы   →" : $"Назначить для «{target.Caption}»   →";
            if (Bold.GetStringSize(assign, fontSize: 16).X > 280) assign = "Назначить сборку   →";
            Place(actions, ActionButton(assign, () => target.Assign(build), AtlasAction.Primary),
                653, 7, 300, 46).Name = "AssignBuild";
        }
        else
            Place(actions, ActionButton("Подготовить пробный бой   →", () => prepare!(build), AtlasAction.Primary),
                653, 7, 300, 46).Name = "PrepareBuild";
    }

    private static string Channel(SensorChannel channel) => channel switch
    {
        SensorChannel.Visual => "видео", SensorChannel.Heat => "тепло", SensorChannel.Sound => "звук",
        SensorChannel.Vibration => "вибрация", SensorChannel.Radio => "радиоприём", SensorChannel.Radar => "радар",
        SensorChannel.Rangefinder => "дальномер", SensorChannel.Lidar => "лидар",
        _ => throw new ArgumentOutOfRangeException(nameof(channel))
    };
}
