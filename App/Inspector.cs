using Godot;

namespace Nrtk;

public partial class Battle
{
    private static readonly Color Ink = new("182c2d"), Muted = new("586a68"), Rule = new("d7ddd6");
    private static readonly Color Teal = new("006e70"), Red = new("b5482b"), Mint = new("a6e6cb");
    private static Color Team(int index) => index == 0 ? Teal : Red;
    private readonly Button[] roles = new Button[3], speeds = new Button[4], units = new Button[2];
    private Button play = null!, grid = null!, filter = null!;
    private RichTextLabel feed = null!;
    private Workshop? workshop;
    private Label notice = null!;
    private Godot.Timer hideNotice = null!;
    private Font bold = null!;
    private int role, selected, printed;
    private bool detailed;
    private ActorProfile[] Actors => episode.Scenario.Actors;
    private ActorProfile Selected => Actors[selected];
    private static (string Title, string Marker) PayloadState(bool present, bool available, int charges, double? durability = null) =>
        !present ? ("Нет на борту", " · без нагрузки") : available ? ("Доступна", "") :
        durability == 0 ? ("Повреждена", " · урон") :
        charges == 0 ? ("Нет зарядов", " · нет зарядов") : ("Недоступна", " · отказ");

    private bool Stale(long sample) => episode.NowUs - sample >= Selected.MaxAgeUs;

    private void SetupWindow()
    {
        GetWindow().MinSize = new(928, 608);
        bold = new FontVariation { BaseFont = ThemeDB.FallbackFont, VariationEmbolden = 0.65f };
        relief = Relief.Render(episode.Terrain, MapSize);
        Paint(MakeButton("Конструктор", 150, 19, 130, 38, ShowWorkshop), Teal, Colors.White);
        play = MakeButton("Старт", 445, 17, 138, 42, Play);
        play.TooltipText = "Запуск и пауза · Пробел";
        Paint(play, Mint, Ink);
        for (int i = 0; i < speeds.Length; i++)
        {
            int speed = 1 << i;
            speeds[i] = MakeButton($"{speed}×", 595 + i * 48, 19, 43, 38, () => SetSpeed(speed));
        }
        Paint(MakeButton("Сначала", 800, 19, 96, 38, Restart), new("34494a"), Colors.White);
        var save = MakeButton("Сохранить", 908, 19, 112, 38, Save);
        var load = MakeButton("Загрузить", 1028, 19, 108, 38, LoadBattle);
        save.TooltipText = "Записать бой поверх предыдущего сохранения · F5";
        load.TooltipText = "Открыть сохранённый бой на паузе · F9";
        Paint(save, new("34494a"), Colors.White);
        Paint(load, new("34494a"), Colors.White);
        notice = new Label
        {
            Position = new(50, 600), Size = new(580, 64), Visible = false, ClipText = true,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        AddChild(notice);
        hideNotice = new Godot.Timer { OneShot = true };
        hideNotice.Timeout += notice.Hide;
        AddChild(hideNotice);
        for (int i = 0; i < roles.Length; i++)
        {
            int index = i;
            roles[i] = MakeButton(i == 0 ? "Исследователь" : Actors[i - 1].Actor,
                i == 0 ? 708 : 770 + 124 * i, 117, i == 0 ? 180 : 118, 36, () => ChangeRole(index));
        }
        for (int i = 0; i < units.Length; i++)
        {
            int index = i;
            units[i] = MakeButton(Actors[i].Vehicle, 708 + 217 * i, 181, 210, 40, () => Select(index));
        }
        nodes = MakeButton("Узлы", 864, 471, 106, 32, () => ShowNodes());
        Paint(nodes, Teal, Colors.White);
        nodes.TooltipText = "Оборудование выбранной машины · Пауза";
        grid = MakeButton("Сетка", 577, 691, 59, 26, ToggleGrid);
        filter = MakeButton("Все события", 982, 471, 154, 32, () =>
        {
            detailed = !detailed;
            ResetFeed();
        });
        filter.TooltipText = "Показать или скрыть передачу пакетов и повседневные измерения";
        Paint(filter, new("e0ebe5"), Ink);
        feed = new RichTextLabel
        {
            Name = "Journal", Position = new(708, 516), Size = new(434, 223),
            ScrollFollowing = true, SelectionEnabled = true, AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        feed.AddThemeFontSizeOverride("normal_font_size", 14);
        feed.AddThemeColorOverride("default_color", Ink);
        feed.AddThemeConstantOverride("line_separation", 4);
        AddChild(feed);
        ResetFeed();
    }

    private Button MakeButton(string text, int x, int y, int width, int height, Action action)
    {
        var button = new Button { Text = text, Position = new(x, y), Size = new(width, height) };
        button.AddThemeFontOverride("font", bold);
        button.AddThemeFontSizeOverride("font_size", 15);
        button.Pressed += action;
        AddChild(button);
        return button;
    }

    private static void Paint(Button button, Color background, Color foreground)
    {
        var box = new StyleBoxFlat { BgColor = background };
        box.SetCornerRadiusAll(6);
        button.AddThemeStyleboxOverride("normal", box);
        var hover = (StyleBoxFlat)box.Duplicate();
        hover.BgColor = background.Lerp(foreground, 0.12f);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", hover);
        foreach (string name in new[] { "font_color", "font_hover_color", "font_pressed_color" })
            button.AddThemeColorOverride(name, foreground);
    }

    private void Play()
    {
        if (episode.Finished) Restart();
        episode.Paused = !episode.Paused;
        if (saveRequested) SavePending();
        RefreshControls();
    }

    private void SetSpeed(int speed)
    {
        episode.Speed = speed;
        RefreshControls();
    }

    private void ShowWorkshop()
    {
        if (workshop == null)
        {
            var panel = new Workshop();
            AddChild(panel);
            try
            {
                panel.Initialize(catalogJson, scenarioJson, cutReturnUs);
            }
            catch (Exception error)
            {
                panel.QueueFree();
                Notify($"Не удалось открыть каталог. {LocalFile.Explain(error)}", true);
                return;
            }
            panel.Closed += ReturnToMap;
            panel.Started += next => { ReturnToMap(); Open(next); };
            workshop = panel;
        }
        episode.Paused = true;
        if (saveRequested) SavePending();
        foreach (var control in GetChildren().OfType<Control>()) control.Visible = control == workshop;
    }

    private void ReturnToMap()
    {
        foreach (var control in GetChildren().OfType<Control>()) control.Visible = control != workshop && control != notice;
        RefreshControls();
        if (saveRequested) SavePending();
    }

    private void Notify(string text, bool error = false)
    {
        hideNotice.Stop();
        var background = new StyleBoxFlat { BgColor = error ? Red : Ink };
        background.SetCornerRadiusAll(6);
        notice.AddThemeStyleboxOverride("normal", background);
        notice.Text = text;
        notice.Show();
        if (!saveRequested) hideNotice.Start(error ? 8 : 4);
    }

    private void Restart() => Open(episode.Restart());

    private void Open(Episode next)
    {
        saveRequested = false;
        notice.Hide();
        episode = next;
        episode.Paused = true;
        ResetFeed();
    }

    private void ChangeRole(int index)
    {
        role = index;
        if (role > 0) selected = role - 1;
        ResetFeed();
    }

    private void Select(int index)
    {
        if (role != 0) return;
        selected = index;
        RefreshControls();
    }

    private void ToggleGrid()
    {
        showGrid = !showGrid;
        RefreshControls();
    }

    public override void _Input(InputEvent input)
    {
        if (workshop?.Visible == true) return;
        if (diagnostics != null)
        {
            if (input is InputEventKey { Pressed: true, Keycode: Key.Escape })
            {
                CloseNodes();
                GetViewport().SetInputAsHandled();
            }
            return;
        }
        if (input is not InputEventKey { Pressed: true, Echo: false } key) return;
        switch (key.Keycode)
        {
            case Key.Space: Play(); break;
            case Key.F2: ShowWorkshop(); break;
            case Key.F5: Save(); break;
            case Key.F9: LoadBattle(); break;
            case Key.Key1: case Key.Key2: case Key.Key3: ChangeRole((int)(key.Keycode - Key.Key1)); break;
            case Key.Left: Select(0); break;
            case Key.Right: Select(1); break;
            case Key.Up: SetSpeed(Math.Min(8, 2 * (int)episode.Speed)); break;
            case Key.Down: SetSpeed(Math.Max(1, (int)episode.Speed / 2)); break;
            default: return;
        }
        GetViewport().SetInputAsHandled();
    }

    public override void _GuiInput(InputEvent input)
    {
        if (role != 0 || input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click)
            return;
        foreach (var machine in episode.Machines)
            if (click.Position.DistanceTo(Pixel(machine.Pose.Position)) < 30)
                Select(Array.FindIndex(Actors, a => a.Vehicle == machine.Vehicle));
    }

    private void RefreshControls()
    {
        play.Text = episode.Finished ? "Ещё раз" : !episode.Paused ? "Пауза" :
            episode.NowUs == 0 ? "Начать бой" : "Продолжить";
        for (int i = 0; i < speeds.Length; i++)
            Paint(speeds[i], episode.Speed == (1 << i) ? Mint : new("34494a"), episode.Speed == (1 << i) ? Ink : Colors.White);
        for (int i = 0; i < roles.Length; i++)
            Paint(roles[i], i == role ? Ink : new("e9ede9"), i == role ? Colors.White : Ink);
        for (int i = 0; i < units.Length; i++)
        {
            units[i].Visible = role == 0 || i == selected;
            units[i].Position = new(708 + (role == 0 ? i * 217 : 0), 181);
            units[i].Text = $"{Actors[i].Vehicle}   /   {Actors[i].Side}";
            Paint(units[i], i == selected ? Team(i) : new Color(Team(i), 0.12f), i == selected ? Colors.White : Team(i));
        }
        Paint(grid, showGrid ? Ink : Rule, showGrid ? Colors.White : Ink);
        nodes.Visible = role == 0;
        filter.Text = detailed ? "Все события" : "Главное";
        QueueRedraw();
    }

    private void ResetFeed()
    {
        printed = 0;
        feed.Clear();
        RefreshControls();
        Refresh();
    }

    private void Refresh()
    {
        var entries = role == 0 ? episode.Events : episode.EventsFor(Selected.Actor);
        while (printed < entries.Count)
        {
            Entry item = entries[printed++];
            if (!detailed && (item.Kind is "queued" or "sending" or "sent" or "received" or "telemetry"
                || item.Kind == "sample" && item.TimeUs > 0))
                continue;
            feed.PushColor(Muted);
            feed.AddText($"{item.TimeUs / 1e6:00.000}   ");
            feed.Pop();
            int source = Array.FindIndex(Actors, a => a.Actor == item.Source || a.Vehicle == item.Source);
            feed.PushColor(source < 0 ? Ink : Team(source));
            feed.AddText((item.Kind == "start" ? "Долина" : item.Source) + "   ");
            feed.Pop();
            string detail = item.Detail;
            if (detail.EndsWith(" с")) detail = detail[..^2] + "\u00a0с";
            feed.AddText(detail + "\n");
        }
        if (episode.Finished) RefreshControls();
        QueueRedraw();
    }

    private void Text(float x, float y, string value, int size, Color color, bool strong = false) =>
        DrawString(strong ? bold : ThemeDB.FallbackFont, new(x, y), value, fontSize: size, modulate: color);

    public override void _Draw()
    {
        if (relief == null) return;
        DrawRect(new Rect2(0, 0, 1160, 760), new Color("fbfaf6"));
        DrawRect(new Rect2(0, 0, 1160, 76), Ink);
        for (int row = 0; row < 3; row++)
            DrawPolyline([new(24, 36 + 8 * row), new(40, 23 + 8 * row), new(56, 36 + 8 * row)], Mint, 3, true);
        Text(70, 47, "НРТК", 24, Colors.White, true);

        string status = episode.Finished ? "Итог" : episode.Paused ? "Пауза" : "Идёт бой";
        Text(293, 30, status, 14, Mint, true);
        Text(293, 57, $"{episode.NowUs / 1e6:00.0} / {episode.Scenario.DurationUs / 1e6:0} с", 21, Colors.White, true);
        DrawRect(new Rect2(0, 73, 1160f * episode.NowUs / episode.Scenario.DurationUs, 3), Mint);

        ActorView? view = role == 0 ? null : episode.View(Selected.Actor);
        DrawMap(view);
        Text(708, 105, "ПРЕДСТАВЛЕНИЕ", 13, Muted, true);
        if (role == 0 && episode.CutReturnUs != null)
            Text(919, 105, "С разрывом обратного канала", 13, Red, true);
        RuleAt(166);
        if (view == null)
        {
            Machine machine = episode.Machines.Single(m => m.Vehicle == Selected.Vehicle);
            Text(708, 248, $"Оператор {Selected.Actor}   ·   {PositionText(machine.Pose)}", 15, Muted);
            Metrics(machine.HasBattery, machine.EnergyUj, machine.HasPayload, machine.Charges,
                machine.Drive, machine.Camera, machine.Payload, machine.Durability);
            if (machine.HasPayload) Text(708, 372, $"Прочность нагрузки   {machine.Durability:0.0}", 15, Ink, true);
        }
        else
        {
            Text(944, 206, $"Оператор {view.Actor}", 15, Muted);
            if (view.Self is { } self)
            {
                string state = Stale(self.SampleUs) ? "Устарело" : "Данные";
                string age = $"{state}   {Age(self.SampleUs)} назад";
                string estimate = $"{PositionText(self.Pose)} ±{Measure(self.ErrorM)} м";
                var color = Stale(self.SampleUs) ? Red : Muted;
                if (episode.Terrain.Contains(self.Pose.Position))
                    Text(708, 248, $"{age}   ·   {estimate}", 14, color);
                else
                {
                    Text(708, 238, $"{age}   ·   Оценка вне карты", 14, color);
                    Text(708, 257, estimate, 14, color);
                }
                Metrics(self.HasBattery, self.EnergyUj, self.HasPayload, self.Charges, self.Drive, self.Camera, self.Payload);
            }
            else Text(708, 273, "Ожидание первой телеметрии", 18, Muted);
            var c = view.Contact;
            if (c == null) Text(708, 372, "Нет отметок камеры", 15, Ink, true);
            else
            {
                string mark = episode.Terrain.Contains(c.Estimate) ? $"Камера {c.Source}" : "Отметка вне карты";
                Text(708, 372, $"{mark}   ·   ±{Measure(c.ErrorM)} м   ·   {Age(c.SampleUs)} назад", 15,
                    Stale(c.SampleUs) ? Red : Ink, true);
            }
        }

        DrawRect(new Rect2(708, 390, 428, 64), new Color("eeeede"));
        if (episode.Finished && view == null)
        {
            for (int i = 0; i < episode.Results.Count; i++)
            {
                var outcome = episode.Results[i];
                string mark = outcome.Achieved ? "Цель достигнута" : "Цель не достигнута";
                Text(722, 415 + i * 23, $"{outcome.Side}   ·   {mark}", 15, Ink, true);
                if (!outcome.Achieved) Text(955, 415 + i * 23, outcome.Reason, 14, Red);
            }
        }
        else
        {
            Text(722, 415, "Задача к концу боя", 15, Ink, true);
            string requirement = episode.Scenario.Goals.Single(g => g.Side == Selected.Side).Function switch
            {
                FunctionKind.Drive => "рабочим приводом",
                FunctionKind.Camera => "рабочей камерой",
                FunctionKind.Payload => "доступной нагрузкой",
                FunctionKind.Controller => "рабочим контроллером",
                FunctionKind.Radio => "доступной связью",
                _ => throw new InvalidOperationException()
            };
            Text(722, 439, $"Сохранить в зоне машину с {requirement}", 15, Ink);
        }
        Text(708, 495, "Журнал боя", 21, Ink, true);
        RuleAt(507);
        if (feed.GetTotalCharacterCount() == 0)
            Text(708, 545, "Событий пока нет", 15, Muted);
    }

    private void RuleAt(int y) => DrawLine(new(708, y), new(1136, y), Rule);

    private string Age(long sampleUs) => $"{(episode.NowUs - sampleUs) / 1e6:0.0} с";

    private static string Measure(double meters) =>
        Math.Abs(meters) < 10_000 ? $"{meters:0.0}" : $"{meters:g4}";

    private static string PositionText(Pose pose) =>
        $"X {Measure(pose.Position.X)}   Y {Measure(pose.Position.Y)} м";

    private void Metrics(bool hasBattery, long energy, bool hasPayload, int charges,
        bool drive, bool camera, bool payload, double? durability = null)
    {
        Text(708, 279, "БАТАРЕЯ", 13, Muted, true);
        Text(861, 279, "ЗАРЯДЫ", 13, Muted, true);
        Text(983, 279, "НАГРУЗКА", 13, Muted, true);
        Text(708, 309, hasBattery ? $"{energy / 3.6e9:0.00} Вт·ч" : "Нет на борту", hasBattery ? 21 : 17, Ink, true);
        Text(861, 309, hasPayload ? $"{charges}" : "—", 21, Ink, true);
        Text(983, 309, PayloadState(hasPayload, payload, charges, durability).Title, 20, payload ? Teal : Red, true);
        Text(708, 345, $"Привод   {(drive ? "работает" : "недоступен")}       Камера   {(camera ? "работает" : "недоступна")}", 15, Ink);
    }
}
