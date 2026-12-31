using System.Globalization;
using Godot;

namespace Nrtk;

public partial class Workshop
{
    private readonly ScrollContainer scroll = new() { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
    private readonly MarginContainer fieldInset = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private readonly VBoxContainer fields = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkBegin };
    private Button apply = null!;
    private int page, item;
    private bool dirty;
    private Func<Build> read = null!;

    private static string NameOf(PartKind kind) => kind switch
    {
        PartKind.Controller => "Контроллер", PartKind.Drive => "Движитель", PartKind.Camera => "Камера",
        PartKind.Radio => "Радиостанция", PartKind.Payload => "Нагрузка", PartKind.Battery => "Батарея",
        PartKind.Generator => "Генератор", PartKind.Converter => "Преобразователь", PartKind.Joint => "Подвижный узел",
        PartKind.Winch => "Лебёдка", PartKind.Cargo => "Груз", PartKind.Module => "Модуль", _ => "Платформа"
    };

    private static string NameOf(Service service) => service switch
    {
        Service.Power => "Питание", Service.Data => "Данные", Service.Control => "Управление", _ => "Крепление"
    };

    private void Properties(int index, int? channel = null)
    {
        heading.Text = heading.TooltipText = PartName(selected);
        section.Clear();
        foreach (string name in new[] { "Свойства и внешний вид", "Размещение", "Крепления и разъёмы",
            "Соединения", "Функции и управление", "Питание", "Защита" })
            section.AddItem(name);
        if (Current.Profile.Joint != null) section.AddItem("Ход механизма");
        if (Current.Profile.Kind == PartKind.Module) section.AddItem("Подавление", 8);
        section.AddSeparator("Профили сборки");
        section.AddItem("Движение", 10);
        section.AddItem("Полёт и запуск", 11);
        section.AddItem("Наблюдение", 12);
        section.AddItem("Каналы наблюдения", 15);
        section.AddItem("Сигналы и навигация", 16);
        section.AddItem("Связь", 13);
        section.AddItem("Выносные узлы", 17);
        section.AddItem("Игровая нагрузка", 14);
        if (channel is int cursor) ShowPage(section.GetItemIndex(15), cursor);
        else ShowPage(index);
    }

    private void ShowPage(int index, int cursor = 0)
    {
        page = index;
        item = cursor;
        section.Select(index);
        scroll.ScrollVertical = 0;
        foreach (var field in fields.GetChildren())
        {
            fields.RemoveChild(field);
            field.QueueFree();
        }
        propertyNumberVoice.Reset();
        fieldInset.AddThemeConstantOverride("margin_right", page == 0 ? 8 : 0);
        fields.AddThemeConstantOverride("separation", 7);
        read = section.GetItemId(index) switch
        {
            0 => General(), 1 => Placement(), 2 => Ports(), 3 => Connections(),
            4 => Functions(), 5 => Power(), 6 => Protection(), 7 => Mechanism(), 8 => Suppression(),
            10 => Drive(), 11 => Flight(), 12 => Camera(), 13 => Radio(), 14 => Payload(),
            15 => Sensors(), 16 => Signals(), 17 => RemoteNodes(),
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };
        dirty = false;
        RefreshCopy();
        apply.Text = section.GetItemId(page) is 1 or 3 ? "Примерить" : "Применить";
    }

    private bool Clean()
    {
        if (trial != null)
        {
            Say("Сначала подтвердите или отмените примерку.", true);
            return false;
        }
        if (dirty) Say("Есть правки в полях. Завершите правку или нажмите «Сбросить поля».", true);
        return !dirty;
    }

    private void Changed()
    {
        if (dirty) return;
        apply.Text += "   •";
        dirty = true;
        CopyEdited();
    }

    private void Apply()
    {
        if (propertyNumberVoice.Busy) return;
        var next = read();
        if (page == 0 && ReferenceEquals(next, draft))
        {
            ShowPage(page);
            Say(report.Problem ?? "Свойства совпадают с рабочей копией. Изменений нет.", report.Problem != null);
            return;
        }
        try { next.Design.Validate(false); }
        catch (ArgumentException error) when (page == 0)
        {
            Say($"{error.Message} Исправьте значения или нажмите «Сбросить поля».", true);
            return;
        }
        if (section.GetItemId(page) is 1 or 3)
        {
            Preview(next);
            return;
        }
        var previous = draft;
        var before = report;
        Replace(next, selected, page == 0 ? PropertiesUndo(next) : new("настройки", SettingsSubject()));
        if (report.Problem != null) Say(report.Problem, true);
        else if (page == 0 && MassChange(previous, before) is { } change) Say(change, untilEdit: true);
        else Say("Изменения применены к рабочей копии. Сохраните её в каталоге.");
    }

    private string? MassChange(Build previous, WorkshopAssessment before)
    {
        static string Change(double from, double to) => Amount(from) == Amount(to)
            ? Kg(to) : $"{Amount(from)} → {Kg(to)}";

        if (before.MassKg == report.MassKg && before.FreeKg == report.FreeKg)
        {
            double old = previous.Design.Get(selected).Profile.MassKg;
            if (old == Current.Profile.MassKg) return null;
            return $"Масса узла {Change(old, Current.Profile.MassKg)}. Масса машины и запас по массе не изменились.";
        }

        string result = $"Масса машины {Change(before.MassKg, report.MassKg)} · запас {Change(before.FreeKg, report.FreeKg)}";
        static bool CanDrive(WorkshopAssessment state) =>
            state.Functions.Any(f => f.Function == FunctionKind.Drive && f.Problem == null);
        if (draft.Flight != null || !CanDrive(before) || !CanDrive(report)) return result;

        string was = Amount(EquipmentCatalog.SpeedLimits(previous).Fitted);
        string now = Amount(EquipmentCatalog.SpeedLimits(draft).Fitted);
        return was == now ? result : result +
            $"\nПредел скорости по загрузке {was} → {now} м/с.\nВ бою влияют также грунт и доступная мощность.";
    }

    private string SettingsSubject()
    {
        string name = section.GetItemText(page);
        return section.GetItemId(page) >= 10 ? name : $"{PartName(selected)} · {name}";
    }

    private UndoHint PropertiesUndo(Build next)
    {
        var before = Current.Profile;
        var after = next.Design.Get(selected).Profile;
        string subject = WorkshopNames.Part(next.Design, selected);
        string? mass = after.MassKg == before.MassKg ? null : $"{after.MassKg} → {before.MassKg} кг";
        bool renamed = after.Name != before.Name;
        if (renamed) subject += $" → {PartName(selected)}";
        var rest = after with { Name = before.Name, MassKg = before.MassKg };
        if (rest == before &&
            next.Design.CapacityKg == Design.CapacityKg &&
            next.Design.Included.Contains(selected) == Design.Included.Contains(selected))
        {
            if (renamed && mass == null) return new("название", subject);
            if (!renamed && mass != null) return new("масса", subject, mass);
        }
        return new("свойства", subject, mass == null ? null : $"· масса {mass}");
    }

    private Build Update(PartProfile p, bool? included = null, double? offset = null)
    {
        var parts = Design.Parts.Select(x => x.Id == selected ? x with { Profile = p, Offset = offset ?? x.Offset } : x).ToArray();
        string[] ids = included switch
        {
            true => Design.Included.Append(selected).Distinct().ToArray(),
            false => Design.Included.Where(id => id != selected).ToArray(),
            _ => Design.Included
        };
        return draft with { Design = Reweigh(parts, ids) };
    }

    private void Hint(string text)
    {
        var label = page == 0 ? AtlasUi.Text(text, 14, AtlasUi.Muted) : Text(text, 14, Muted);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        fields.AddChild(label);
    }

    private LineEdit InputField(string label, string value, bool wide = false, NumericVoiceKind? numeric = null)
    {
        var row = wide ? (BoxContainer)new VBoxContainer() : new HBoxContainer();
        var caption = page == 0 ? AtlasUi.Text(label, 14, Ink, true) : Text(label, 14, Ink);
        caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        if (page == 0) caption.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        var control = Editable(value, page == 0 ? 220 : 103);
        control.AccessibilityName = label;
        if (numeric is { } kind) RegisterPropertyNumber(control, label, kind);
        else RegisterPropertyText(control, label);
        row.AddChild(caption);
        row.AddChild(control);
        fields.AddChild(row);
        return control;
    }

    private LineEdit Editable(string value, int width)
    {
        var control = Field(value);
        control.CustomMinimumSize = new(width, 32);
        control.TextChanged += _ => { if (control.IsInsideTree()) Changed(); };
        control.TextSubmitted += _ => apply.EmitSignal(BaseButton.SignalName.Pressed);
        return control;
    }

    private Func<T> Number<T>(string label, T value, NumericVoiceKind kind = NumericVoiceKind.Number)
        where T : struct, System.Numerics.INumber<T>
    {
        var input = InputField(label, value.ToString(null, CultureInfo.InvariantCulture), numeric: kind);
        return () => Parse<T>(input.Text, label);
    }

    private Func<T?> Optional<T>(string label, T? value) where T : struct, System.Numerics.INumber<T>
    {
        var input = InputField(label, value?.ToString(null, CultureInfo.InvariantCulture) ?? "", numeric: NumericVoiceKind.Number);
        return () => string.IsNullOrWhiteSpace(input.Text) ? null : Parse<T>(input.Text, label);
    }

    private static T Parse<T>(string text, string label) where T : struct, System.Numerics.INumber<T> =>
        T.TryParse(text.Replace(',', '.'), CultureInfo.InvariantCulture, out var v) && T.IsFinite(v)
            ? v : throw new ArgumentException($"Проверьте число в поле «{label}».");

    private Func<long> Micro(string label, long value, NumericVoiceKind kind = NumericVoiceKind.Number)
    {
        var readValue = Number(label, value / 1_000_000m, kind);
        return () => checked((long)decimal.Round(readValue() * 1_000_000m));
    }

    private CheckBox Tick(string label, bool value)
    {
        var control = new CheckBox { Text = label, ButtonPressed = value };
        control.AddThemeColorOverride("font_focus_color", Ink);
        foreach (var name in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color" })
            control.AddThemeColorOverride(name, Ink);
        control.AddThemeFontSizeOverride("font_size", 14);
        control.Toggled += _ => Changed();
        fields.AddChild(control);
        return control;
    }

    private OptionButton Pick(IEnumerable<string> names, int index)
    {
        var options = Choice(names);
        options.Select(index);
        options.ItemSelected += _ => Changed();
        fields.AddChild(options);
        return options;
    }

    private void Browse(IEnumerable<string> names)
    {
        var menu = Choice(names);
        menu.Select(item);
        menu.ItemSelected += i =>
        {
            if (Clean()) ShowPage(page, (int)i);
            else menu.Select(item);
        };
        fields.AddChild(menu);
    }

    private Func<Build> General()
    {
        Func<double> Measure(string label, double value, bool allowZero = false)
        {
            var input = InputField(label, value.ToString(CultureInfo.InvariantCulture), numeric: NumericVoiceKind.Number);
            return () =>
            {
                try
                {
                    double amount = Parse<double>(input.Text, label);
                    if (amount > 0 || allowZero && amount == 0) return amount;
                    throw new ArgumentException($"«{label}» · введите число " +
                        (allowZero ? "не меньше нуля." : "больше нуля."));
                }
                catch (ArgumentException) { input.GrabFocus(); throw; }
            };
        }

        var p = Current.Profile;
        var name = InputField("Название", p.Name, true);
        var mass = Measure("Масса, кг", p.MassKg);
        Hint(p.Functions.Contains(FunctionKind.Camera)
            ? "Масса не меняет дальность камеры, защиту и цену. Загрузка может влиять на скорость и расход энергии."
            : "Масса не меняет защиту и цену. Загрузка может влиять на скорость и расход энергии.");
        var length = Measure("Длина, м", p.LengthM);
        var width = Measure("Ширина, м", p.WidthM);
        var height = Measure("Высота, м", p.HeightM);
        Hint("Размеры влияют на монтаж и столкновения.");

        fields.AddChild(new ColorRect { Color = AtlasUi.Rule, CustomMinimumSize = new(0, 1) });
        var capacity = Current == Design.Root ? Measure("Доп. нагрузка, кг", Design.CapacityKg, true) : null;
        var tow = Current != Design.Root ? Measure("Буксировка, Дж/м", p.TowJoulesPerMeter, true) : null;
        Hint(Current == Design.Root
            ? "Лимит массы съёмных узлов и груза влияет на цену платформы."
            : "Расход энергии на метр пути, когда этот узел буксируют.");
        bool included = Design.Included.Contains(selected);
        var fixedPart = Current == Design.Root ? null : Tick("В опорной комплектации", included);
        Hint($"Опорная масса · {Kg(Design.ReferenceKg)}. Постоянные узлы нельзя снять. Их масса уже учтена и не расходует запас для груза.");

        var original = Color.FromString(p.Skin, Teal);
        var color = new ColorPickerButton
        {
            Color = original, EditAlpha = false, CustomMinimumSize = new(0, 32), AccessibilityName = "Цвет узла"
        };
        color.ColorChanged += _ => Changed();
        Hint("Цвет узла не влияет на свойства.");
        fields.AddChild(color);
        Hint("Идентификатор узла для команд");
        var id = Field(selected);
        id.Editable = false;
        id.AccessibilityName = "Идентификатор узла для команд";
        fields.AddChild(id);
        return () =>
        {
            if (string.IsNullOrWhiteSpace(name.Text))
            {
                name.GrabFocus();
                throw new ArgumentException("Введите название узла.");
            }
            var profile = p with
            {
                Name = name.Text == p.Name ? p.Name : name.Text.Trim(), MassKg = mass(), LengthM = length(),
                WidthM = width(), HeightM = height(), TowJoulesPerMeter = tow?.Invoke() ?? p.TowJoulesPerMeter,
                Skin = color.Color == original ? p.Skin : "#" + color.Color.ToHtml(false)
            };
            double limit = capacity?.Invoke() ?? Design.CapacityKg;
            if (profile == p && limit == Design.CapacityKg && (fixedPart?.ButtonPressed ?? included) == included)
                return draft;
            var next = Update(profile, fixedPart?.ButtonPressed);
            return next with { Design = next.Design with { CapacityKg = limit } };
        };
    }

    private Func<Transform3> TransformFields(Transform3 t, OptionButton? mount = null)
    {
        Func<double> Coordinate(string label, Func<Transform3, double> value)
        {
            var field = InputField(label, value(t).ToString(CultureInfo.InvariantCulture), numeric: NumericVoiceKind.Number);
            if (mount != null) mount.ItemSelected += i =>
                field.Text = value(i > 0 ? default : Design.PoseOf(selected)).ToString(CultureInfo.InvariantCulture);
            return () => Parse<double>(field.Text, label);
        }
        var x = Coordinate("X, м", p => p.X);
        var y = Coordinate("Y, м", p => p.Y);
        var z = Coordinate("Z, м", p => p.Z);
        var yaw = Coordinate("Поворот, рад", p => p.Yaw);
        return () => new(x(), y(), z(), yaw());
    }

    private Func<Build> Placement()
    {
        var p = Current;
        if (p == Design.Root)
        {
            Hint("Сценарий задаёт координаты X, Y и направление корпуса. Z — высота центра платформы над грунтом.");
            var z = Number("Высота центра Z, м", p.Local.Z);
            return () => draft with { Design = Design.Move(p.Id, null, null, p.Local with { Z = z() }) };
        }

        var slots = (from parent in Design.Parts where parent.Id != selected
                     from port in parent.Profile.Ports
                     where port.Direction != PortDirection.In && port.Services.Contains(Service.Mount)
                     select (parent.Id, port)).ToArray();
        string Describe((string Id, Port port) s)
        {
            int n = Design.Parts.Count(c => c.Parent == s.Id && c.Mount == s.port.Id);
            return $"{PartName(s.Id)} / {WorkshopNames.Mount(Design.Get(s.Id), s.port)}   ·   {s.port.Mode}   ·   {n}/{s.port.Slots}";
        }
        Hint("Место   ·   тип   ·   занято / всего");
        var target = Pick(slots.Select(Describe).Prepend("Без крепления"),
            1 + Array.FindIndex(slots, s => s.Id == p.Parent && s.port.Id == p.Mount));
        Hint("Без крепления X, Y и поворот отсчитываются от старта, Z — высота центра над грунтом под частью в метрах. Для закреплённой части все смещения заданы от её крепления.");
        var at = TransformFields(p.Local, target);
        var cargo = Tick("Перевозить как груз", p.Cargo);
        Hint("Смена родителя может разорвать линии. После переноса проверьте соединения.");
        return () =>
        {
            int i = target.Selected - 1;
            var moved = Design.Move(p.Id, i < 0 ? null : slots[i].Id, i < 0 ? null : slots[i].port.Id, at(), cargo.ButtonPressed);
            return draft with { Design = moved };
        };
    }

    private Func<Build> Ports()
    {
        var p = Current.Profile;
        var ports = p.Ports;
        Browse(ports.Select(x => $"{WorkshopNames.Mount(Current, x)}   ·   {x.Mode}").Append("+ Новая точка"));
        bool add = item == ports.Length;
        var port = add ? new Port("точка", "rail", [Service.Mount], PortDirection.Out, default, MaxKg: 2, MaxSizeM: 1) : ports[item];
        var id = InputField("Имя точки", port.Id);
        var mode = InputField("Тип стыковки", port.Mode);
        var direction = Pick(["Вход", "Выход", "Вход и выход"], (int)port.Direction);
        var services = Enum.GetValues<Service>().ToDictionary(s => s, s => Tick(NameOf(s), port.Services.Contains(s)));
        var at = TransformFields(port.At);
        var slots = Number("Число мест > 0", port.Slots);
        var kg = Number("Предел массы, кг", port.MaxKg);
        var size = Number("Габарит, м", port.MaxSizeM);
        var yaw = Number("Отклонение ±, рад", port.MaxYaw);
        var watts = Number("Питание, Вт", port.Watts);
        var bytes = Number("Данные, байт/с", port.BytesPerSecond);
        var release = Tick("Разъёмное крепление", port.Releasable);
        if (!add) fields.AddChild(Button("Удалить точку", () => Delete(Update(p with { Ports = ports.Where(x => x != port).ToArray() }))));
        return () =>
        {
            var value = new Port(id.Text.Trim(), mode.Text.Trim(), services.Where(x => x.Value.ButtonPressed).Select(x => x.Key).ToArray(),
                (PortDirection)direction.Selected, at(), slots(), kg(), size(), watts(), bytes(), yaw(), release.ButtonPressed);
            return Update(p with { Ports = add ? [.. ports, value] : ports.Select(x => x == port ? value : x).ToArray() });
        };
    }

    private void Delete(Build next)
    {
        if (!Clean()) return;
        next.Design.Validate(false);
        if (page == 3) Preview(next);
        else
        {
            Replace(next, selected, new("удаление", SettingsSubject()));
            Say("Удалено из рабочей копии.");
        }
    }

    private Func<Build> Connections()
    {
        var links = Design.Connections;
        var local = links.Where(c => c.From == selected || c.To == selected).ToArray();
        Browse(local.Select(c => $"{NameOf(c.Service)}   ·   {PartName(c.From)} → {PartName(c.To)}").Append("+ Новое соединение"));
        var link = local.ElementAtOrDefault(item);
        var service = Pick(["Питание", "Данные", "Управление"], (int)(link?.Service ?? (view.Layer is Service.Data or Service.Control ? view.Layer.Value : Service.Power)) - 1);
        var ports = (from part in Design.Parts from p in part.Profile.Ports where p.Services.Any(s => s != Service.Mount)
                     select (part.Id, p)).ToArray();
        var source = ports.Where(t => t.p.Direction != PortDirection.In).ToArray();
        var sink = ports.Where(t => t.p.Direction != PortDirection.Out).ToArray();
        string Describe((string Id, Port p) t) => $"{PartName(t.Id)} / {t.p.Id}   ·   {t.p.Mode}";
        Hint("Откуда");
        var from = Pick(source.Select(Describe), Array.FindIndex(source, t => link == null ? t.Id == selected :
            t.Id == link.From && t.p.Id == link.FromPort));
        Hint("Куда");
        var to = Pick(sink.Select(Describe), Array.FindIndex(sink, t => link == null ? t.Id == selected :
            t.Id == link.To && t.p.Id == link.ToPort));
        var efficiency = Number("КПД   0,01…1", link?.Efficiency ?? 1);
        var line = InputField("Имя провода (необязательно)", link?.Line ?? "", true);
        var detach = Tick("Разрывать при снятии", link?.BreakOnDetach ?? true);
        Hint("Для общего провода укажите одно имя у питания и данных. Для выносного узла нужен провод данных до контроллера.");
        if (link != null) fields.AddChild(Button("Удалить соединение",
            () => Delete(draft with { Design = Design with { Connections = links.Where(c => c != link).ToArray() } })));
        return () =>
        {
            if (from.Selected < 0 || to.Selected < 0) throw new ArgumentException("Выберите оба конца соединения.");
            var a = source[from.Selected];
            var b = sink[to.Selected];
            if (a.Id != selected && b.Id != selected) throw new ArgumentException("Выберите один из разъёмов текущей части.");
            var edge = new Connection(a.Id, a.p.Id, b.Id, b.p.Id, (Service)(service.Selected + 1), detach.ButtonPressed,
                string.IsNullOrWhiteSpace(line.Text) ? null : line.Text.Trim(), efficiency());
            return draft with { Design = Design with { Connections = link == null ? [.. links, edge] :
                links.Select(c => c == link ? edge : c).ToArray() } };
        };
    }
}
