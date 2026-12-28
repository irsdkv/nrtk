using System.Globalization;
using Godot;

namespace Nrtk;

public partial class Battle
{
    private Button nodes = null!;
    private ColorRect? diagnostics;

    private void RemoveNodes()
    {
        if (diagnostics == null) return;
        RemoveChild(diagnostics);
        diagnostics.QueueFree();
        diagnostics = null;
    }

    private void CloseNodes()
    {
        RemoveNodes();
        ReturnToMap();
    }

    private void ShowNodes(string? id = null, string message = "")
    {
        if (view != null || episode.PlayerSide != null || roster.Length == 0) return;
        episode.Paused = true;
        foreach (var control in GetChildren().OfType<Control>()) control.Hide();
        RemoveNodes();
        diagnostics = new ColorRect { Color = new("fbfaf6"), Size = new(1160, 760) };
        AddChild(diagnostics);

        var vehicle = Selected.Vehicle;
        var info = episode.Inspect(vehicle);
        var design = info.Design;
        var machine = episode.Machines.Single(m => m.Vehicle == vehicle);
        var active = info.Mechanics.Active;
        var generator = design.Connections.FirstOrDefault(c => c.Service == Service.Power &&
            design.Get(c.From).Profile.Kind == PartKind.Generator);
        string current = id ?? active?.PartId ?? generator?.From ?? design.Root.Id;
        bool allowed = episode.CanSave && !episode.Finished;

        Place(new ColorRect { Color = Ink }, 0, 0, 1160, 76);
        LabelAt($"Узлы   /   {vehicle}", 24, 23, 282, 22, Colors.White, true);
        LabelAt($"{info.Build.Id}   ·   в. {info.Build.Version}", 312, 26, 240, 17, Mint);
        string state = episode.Finished ? "Итог" : "Пауза";
        LabelAt($"{state}   ·   {episode.NowUs / 1e6:0.######} с", 560, 24, 220, 18, Colors.White, true);
        if (!episode.CanSave && !episode.Cycle.Waiting && !NeedsProgram)
            ButtonAt("До конца цикла", 784, 19, 190, () => EndCycle(current), Mint);
        ButtonAt("К карте  ›", 992, 19, 144, CloseNodes, Teal);

        var pale = new Color("e5ece6");
        Place(new ColorRect { Color = pale }, 0, 76, 1160, 84);
        LabelAt($"На борту   {info.OnBoardKg:0.##} кг", 24, 86, 226, 17, Ink, true);
        if (info.MountedKg > 0)
            LabelAt($"Из них аппараты   {info.MountedKg:0.##} кг", 24, 118, 226, 15, Ink);
        var loads = info.Build.PayloadOptions();
        LabelAt(loads.Length == 0 ? "Нет нагрузки"
            : $"Заряды   {machine.Charges} / {loads.Sum(l => l.Charges)}", 258, 86, 192, 17, Ink, true);
        LabelAt(machine.HasBattery ? $"Батарея   {machine.EnergyUj / 3.6e9m:g5} Вт·ч" : "Без батареи",
            258, 118, 192, 15, Ink);
        bool connected = generator != null;
        int running = info.Sources.Count(s => s.Running && design.Get(s.Id).Profile.Kind == PartKind.Generator);
        string supply = !connected ? "нет подключения" : !info.ExternalPower ? "отключены" : $"в работе   {running}";
        LabelAt($"Генераторы   ·   {supply}", 465, 86, 412, 17, Ink, true);
        if (info.Feed is { } feed)
            LabelAt($"Питание контроллера от носителя   ·   {FeedStatus(feed)}", 465, 118, 412, 15, Ink);
        if (connected && allowed)
            ButtonAt(info.ExternalPower ? "Отключить генераторы" : "Включить генераторы", 893, 99, 243, () =>
            {
                episode.SetExternalPower(vehicle, !info.ExternalPower);
                AfterNodeIntervention(current, info.ExternalPower ? "Генераторы отключены." : "Работа генераторов разрешена.");
            }, Teal);

        var tree = PartsTable(info, current);
        Place(new ColorRect { Color = pale }, 750, 176, 390, 483);
        var title = LabelAt("", 770, 193, 350, 20, Ink, true);
        var detail = Place(new RichTextLabel(), 770, 240, 350, 242);
        detail.AddThemeColorOverride("default_color", Ink);
        detail.AddThemeFontSizeOverride("normal_font_size", 15);
        detail.AddThemeConstantOverride("line_separation", 5);
        var controls = Place(new Control(), 770, 490, 350, 159);
        if (info.MechanicalWaiting)
        {
            var waiting = LabelAt("Ожидание питания или канала управления", 770, 505, 350, 16, Red, true);
            waiting.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            waiting.Size = new(350, 72);
        }
        var lines = design.Connections.Select(c => c.Line).OfType<string>().Distinct().ToArray();
        bool canCut = allowed && lines.Length > 0;
        if (canCut)
        {
            var cable = Place(new OptionButton
            {
                Name = "Cable", FitToLongestItem = false, ClipText = true,
                TooltipText = "Разрыв отключит все соединения этого провода в текущем бою"
            }, 750, 689, 204, 38);
            Paint(cable, Ink, Colors.White);
            foreach (string line in lines) cable.AddItem(line);
            ButtonAt("Разорвать провод", 964, 689, 176, () =>
            {
                string line = lines[cable.Selected];
                episode.CutLine(vehicle, line);
                AfterNodeIntervention(current, $"Провод «{line}» разорван. Его соединения отключены.");
            }, Red);
        }
        int width = canCut ? 706 : 1112;
        var hint = LabelAt(message, 24, 681, width, 16, Teal, true);
        hint.Size = new(width, 60);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        string guidance = episode.Finished ? "Бой завершён. Доступен только просмотр." :
            !allowed ? "Для вмешательства завершите текущий цикл. После этого бой останется на паузе." :
            "Выберите узел для просмотра связей и операций. Вмешательства исследователя записываются в журнал.";
        if (message == "") hint.Text = guidance;
        tree.ItemSelected += () =>
        {
            hint.Text = guidance;
            hint.AddThemeColorOverride("font_color", Teal);
            current = tree.GetSelected().GetMetadata(0).AsString();
            ShowPart();
        };
        ShowPart();

        void ShowPart()
        {
            title.Text = WorkshopNames.Part(design, current);
            detail.Text = Description(info, design.Get(current));
            detail.ScrollToLine(0);
            foreach (var child in controls.GetChildren())
            {
                controls.RemoveChild(child);
                child.QueueFree();
            }
            if (allowed) ShowActions(info, current, controls, hint);
        }
    }

    private T Place<T>(T child, int x, int y, int width, int height) where T : Control
    {
        child.Position = new(x, y);
        child.Size = new(width, height);
        diagnostics!.AddChild(child);
        return child;
    }

    private Label LabelAt(string value, int x, int y, int width, int size, Color color, bool strong = false)
    {
        var label = Place(new Label { Text = value, ClipText = true }, x, y, width, 32);
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        if (strong) label.AddThemeFontOverride("font", bold);
        return label;
    }

    private void ButtonAt(string title, int x, int y, int width, Action run, Color color)
    {
        var button = Place(new Button { Text = title }, x, y, width, 38);
        button.AddThemeFontOverride("font", bold);
        button.AddThemeFontSizeOverride("font_size", 15);
        Paint(button, color, color == Mint ? Ink : Colors.White);
        button.Pressed += run;
    }

    private Tree PartsTable(MachineInfo info, string current)
    {
        var design = info.Design;
        LabelAt("СОСТАВ МАШИНЫ", 24, 181, 190, 14, Muted, true);
        LabelAt("РАЗМЕЩЕНИЕ", 218, 181, 141, 14, Muted, true);
        LabelAt("ПРОЧНОСТЬ", 367, 181, 125, 14, Muted, true);
        LabelAt("СОСТОЯНИЕ И ЗАПАСЫ", 499, 181, 226, 14, Muted, true);
        var tree = Place(new Tree { Columns = 4, HideRoot = true, SelectMode = Tree.SelectModeEnum.Row },
            20, 216, 711, 443);
        tree.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new("f1f3ee") });
        Workshop.StylePartRows(tree, new StyleBoxFlat { BgColor = Teal });
        tree.AddThemeFontSizeOverride("font_size", 15);
        tree.AddThemeConstantOverride("v_separation", 8);
        int[] widths = [194, 149, 132];
        for (int i = 0; i < widths.Length; i++)
        {
            tree.SetColumnExpand(i, false);
            tree.SetColumnCustomMinimumWidth(i, widths[i]);
        }
        var root = tree.CreateItem();
        foreach (var part in design.Parts)
        {
            var health = info.Damage.Parts[part.Id];
            string location = design.Towed(part.Id) ? "На буксире" : !design.OnBoard(part.Id) ? "Вне машины"
                : design.Installed(part.Id) ? "На борту" : "Груз";
            var row = tree.CreateItem(root);
            row.SetMetadata(0, part.Id);
            row.SetText(0, WorkshopNames.Part(design, part.Id));
            row.SetText(1, location);
            row.SetText(2, $"{health.Durability:0.##} / {part.Profile.Resistance.Durability:0.##}");
            row.SetText(3, Condition(info, part, health));
            if (health.Durability == 0 || health.OutageUntilUs > episode.NowUs)
            {
                row.SetCustomBgColor(3, Red);
                row.SetCustomColor(3, Colors.White);
            }
            if (part.Id == current) row.Select(0);
        }
        tree.ScrollToItem(tree.GetSelected());
        return tree;
    }

    private string Condition(MachineInfo info, Part part, PartHealth health)
    {
        if (health.Durability == 0) return "Выведен из строя";
        if (health.OutageUntilUs > episode.NowUs) return $"Отказ до {health.OutageUntilUs / 1e6:0.###} с";
        if (info.Sources.FirstOrDefault(s => s.Id == part.Id) is { } source)
            return part.Profile.Kind == PartKind.Battery ? $"{source.EnergyUj / 3.6e9m:g5} Вт·ч"
                : $"{source.FuelMl:0.###} мл   ·   {(source.Running ? "работает" : "остановлен")}";
        if (part.Profile.Joint is { } joint)
            return $"{part.Offset:0.###} {(joint.Axis == JointAxis.Yaw ? "рад" : "м")}";
        var states = FunctionRows(info, part).Select(row => row.Problem).Distinct().ToArray();
        if (states.Length > 1) return states.Contains(null) ? "Частично доступно" : "Есть ограничения";
        if (states.Length == 1) return states[0] ?? "Доступно";
        return health.Durability < part.Profile.Resistance.Durability ? "Есть повреждения" : "Без повреждений";
    }

    private IEnumerable<(string Name, string? Problem)> FunctionRows(MachineInfo info, Part part)
    {
        foreach (var function in part.Profile.Functions)
        {
            if (function is not (FunctionKind.Camera or FunctionKind.Payload))
            {
                string name = function switch
                {
                    FunctionKind.Controller => "Контроллер", FunctionKind.Drive => "Привод", _ => "Связь"
                };
                yield return (name, info.Unavailable[function]);
                continue;
            }
            foreach (var device in info.Devices.Where(d => d.Part == part.Id && d.Function == function))
            {
                string label = "Наблюдение";
                if (device.Load != null)
                {
                    var load = info.Build.PayloadOptions().Single(p => p.Part == part.Id && p.Effect.Load.Name == device.Load);
                    label = $"{device.Load}   ·   {device.Charges} / {load.Charges} шт.";
                }
                string? busy = device.BusyUntilUs > episode.NowUs ? $"Занят до {device.BusyUntilUs / 1e6:0.###} с" : null;
                yield return (label, device.Problem ?? busy);
            }
        }
    }

    private static string FeedStatus(ControllerFeed feed) => feed.Watts > 0 ? $"{feed.Watts} Вт" : "нет подачи";

    private string Description(MachineInfo info, Part part)
    {
        var profile = part.Profile;
        var design = info.Design;
        string current = part.Id;
        var power = profile.Power ?? PowerProfile.Standard(profile.Kind, info.Build.Assembly);
        string placement = part.Parent is { } parent
            ? $"{WorkshopNames.Part(design, parent)} / {WorkshopNames.Mount(part.Mount!)}"
            : part == design.Root ? "Носитель" : "Вне машины";
        var pose = design.PoseOf(current);
        string frame = design.OnBoard(current) || design.Towed(current) ? "На машине" : "В мире";
        string text = $"{current}   ·   в. {profile.Version}   ·   {profile.MassKg:g} кг\n{placement}\n" +
            $"{frame}   X {pose.X:0.##}   Y {pose.Y:0.##}   Z {pose.Z:0.##} м\n";
        foreach (var (name, problem) in FunctionRows(info, part))
            text += $"{name}   ·   {problem ?? "доступно"}\n";
        if (info.Feed is { } feed && profile.Functions.Contains(FunctionKind.Controller))
            text += $"Вход от носителя «{feed.Carrier}»   ·   {FeedStatus(feed)}\n";
        if (power.OutputWatts > 0) text += $"Предел выдачи   {power.OutputWatts} Вт\n";
        if (profile.Joint is { } joint)
        {
            string range = joint.Axis == JointAxis.Yaw && joint.Min == -Math.PI && joint.Max == Math.PI
                ? "±π рад" : $"{joint.Min:g4} … {joint.Max:g4} {(joint.Axis == JointAxis.Yaw ? "рад" : "м")}";
            text += $"Ход   {range}   ·   {joint.Watts:g} Вт\n";
        }
        if (info.Sources.FirstOrDefault(s => s.Id == current) is { } source)
        {
            text += profile.Kind == PartKind.Battery
                ? $"Заряд   {source.EnergyUj / 3.6e9m:g5} / {power.CapacityUj / 3.6e9m:g5} Вт·ч\n"
                : $"Топливо   {source.FuelMl:0.####} / {power.FuelMl:g} мл\n";
            if (profile.Kind == PartKind.Battery && source.EnergyUj == power.CapacityUj && power.ChargeWatts > 0 &&
                design.Connections.Any(c => c.To == current && c.Service == Service.Power))
                text += "Батарея полна. Зарядка может компенсировать текущий расход без роста запаса.\n";
        }
        if (info.Mechanics.Active is { } active)
        {
            string name = WorkshopNames.Part(design, active.PartId);
            string units = design.Get(active.PartId).Profile.Joint?.Axis == JointAxis.Yaw ? "рад" : "м";
            text += active.Action switch
            {
                MechanicalAction.Place => $"Установка   ·   {name}   ·   трос до {active.Target:0.###} м\n",
                MechanicalAction.Release when design.OnBoard(active.PartId) =>
                    $"Выгрузка   ·   {name}   ·   до {active.Target:0.###} м\n",
                MechanicalAction.Release => $"Падение   ·   {name}   ·   Z {design.PoseOf(active.PartId).Z:0.###} м   ·   {info.Mechanics.FallSpeedMps:0.##} м/с\n",
                _ => $"{name}   ·   цель {active.Target:0.###} {units}\n"
            };
        }
        var connections = design.Connections.Where(c => c.From == current || c.To == current);
        if (!connections.Any()) return text + "\nНет связей по питанию, данным или управлению";
        text += "\nСоединения\n";
        foreach (var c in connections)
        {
            string kind = c.Service switch { Service.Power => "Питание", Service.Data => "Данные",
                Service.Control => "Управление", _ => "Крепление" };
            text += kind + (c.From == current ? "  →  " + WorkshopNames.Part(design, c.To)
                : "  ←  " + WorkshopNames.Part(design, c.From)) +
                (c.Line == null ? "" : $"  ·  провод {c.Line}") + "\n";
        }
        return text.TrimEnd();
    }

    private void ShowActions(MachineInfo info, string current, Control controls, Label hint)
    {
        var design = info.Design;
        var part = design.Get(current);
        var profile = part.Profile;
        var active = info.Mechanics.Active;

        void ActionButton(string label, int x, int y, Action run)
        {
            var button = new Button { Text = label, Size = new(168, 38), Position = new(x, y) };
            button.Pressed += run;
            Paint(button, Teal, Colors.White);
            controls.AddChild(button);
        }
        if (active != null)
        {
            if (active.PartId == current && (active.Action != MechanicalAction.Release || design.OnBoard(current)))
                ActionButton("Отменить", 0, 110, () => Request(new(active.PartId, MechanicalAction.Cancel)));
            return;
        }
        if (profile.Joint is { } drive && design.Installed(current))
        {
            var target = new LineEdit
            {
                Text = part.Offset.ToString(CultureInfo.CurrentCulture), SelectAllOnFocus = true,
                Size = new(168, 38), Position = new(0, 56), TooltipText = "Дробную часть можно отделить запятой или точкой"
            };
            var field = new StyleBoxFlat { BgColor = Colors.White, ContentMarginLeft = 8 };
            field.SetCornerRadiusAll(5);
            target.AddThemeStyleboxOverride("normal", field);
            target.AddThemeColorOverride("font_color", Ink);
            StyleTextSelection(target);
            target.AddThemeColorOverride("caret_color", Teal);
            var (prompt, action) = drive.Axis switch
            {
                JointAxis.Yaw => ("Целевой угол, рад", "Повернуть"),
                JointAxis.Slide => ("Смещение, м", "Выдвинуть"),
                JointAxis.Lift => ("Целевая высота, м", "Задать высоту"),
                _ => ("Длина троса, м", "Задать длину")
            };
            var label = new Label { Text = prompt, Position = new(0, 18) };
            label.AddThemeColorOverride("font_color", Muted);
            controls.AddChild(label);
            controls.AddChild(target);
            ActionButton(action, 182, 56, () =>
            {
                if (double.TryParse(target.Text.Replace(',', '.'), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double value) && double.IsFinite(value))
                    Request(new(part.Id, MechanicalAction.Move, value));
                else Reject("Введите число в пределах хода.");
            });
        }
        if (part.Parent is { } holder && (design.OnBoard(current) || design.Towed(current))
            && !design.Included.Contains(current) && design.PortOf(holder, part.Mount!).Releasable)
        {
            ActionButton("Освободить", 0, 110, () => Request(new(part.Id, MechanicalAction.Release)));
            if (design.Get(holder).Profile.Joint?.Axis == JointAxis.Winch)
                ActionButton("Установить", 182, 110, () => Request(new(part.Id, MechanicalAction.Place)));
        }

        void Request(MechanicalCommand command)
        {
            string? reason = episode.RequestMechanical(Selected.Vehicle, command);
            if (reason == null) AfterNodeIntervention(current, "Запрос принят. Для продолжения вернитесь к карте.");
            else
            {
                Refresh();
                Reject(WorkshopNames.Reason(design, reason));
            }
        }

        void Reject(string reason)
        {
            hint.AddThemeColorOverride("font_color", Red);
            hint.Text = reason;
        }
    }

    private void AfterNodeIntervention(string current, string message)
    {
        FinishAfterIntervention();
        Refresh();
        ShowNodes(current, episode.Finished ? "" : message);
    }

    private void EndCycle(string current)
    {
        try
        {
            episode.Paused = false;
            episode.Advance((episode.Scenario.DurationUs - episode.NowUs) / 1e6 / episode.Speed, true);
            episode.Paused = true;
            bool save = saveRequested;
            if (save) Save();
            Refresh();
            if (episode.Finished) Finish();
            ShowNodes(current, episode.Cycle.Waiting ? "Ожидаются ответы. Вернитесь к карте и откройте «Сеанс»."
                : save ? notice.Text : "");
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }
}
