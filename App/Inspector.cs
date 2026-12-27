using Godot;

namespace Nrtk;

public partial class Battle
{
    private static readonly Color Ink = new("182c2d"), Muted = new("586a68"), Rule = new("d7ddd6");
    private static readonly Color Teal = new("006e70"), Red = new("b5482b"), Mint = new("a6e6cb");
    private bool FirstSide(int index) => Actors[index].Side == Actors[0].Side;
    private Color Team(int index) => FirstSide(index) ? Teal : Red;
    private readonly Button[] speeds = new Button[4];
    private OptionButton roles = null!, units = null!;
    private Button play = null!, filter = null!;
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
        var prepare = MakeButton("Новый бой", 123, 19, 109, 38, () => ShowWorkshop(true));
        prepare.TooltipText = "Готовые составы, карты и сборки · F3";
        Paint(prepare, Teal, Colors.White);
        Paint(MakeButton("Конструктор", 240, 19, 125, 38, () => ShowWorkshop()), new("34494a"), Colors.White);
        play = MakeButton("Старт", 507, 17, 124, 42, Play);
        play.TooltipText = "Запуск и пауза · Пробел";
        Paint(play, Mint, Ink);
        for (int i = 0; i < speeds.Length; i++)
        {
            int speed = 1 << i;
            speeds[i] = MakeButton($"{speed}×", 639 + i * 45, 19, 40, 38, () => SetSpeed(speed));
        }
        Paint(MakeButton("Сначала", 823, 19, 90, 38, Restart), new("34494a"), Colors.White);
        var save = MakeButton("Сохранить", 921, 19, 108, 38, Save);
        var load = MakeButton("Загрузить", 1037, 19, 103, 38, LoadBattle);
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
        roles = Selector("Roles", 708, ChangeRole);
        units = Selector("Units", 928, Select);
        roles.TooltipText = "1 — исследователь, 2–9 — операторы";
        units.TooltipText = "Выбор машины · ← и → или щелчок по карте";
        PopulateRoles();
        nodes = MakeButton("Узлы", 864, 471, 106, 32, () => ShowNodes());
        Paint(nodes, Teal, Colors.White);
        nodes.TooltipText = "Оборудование выбранной машины · Пауза";
        MapControls();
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

    private OptionButton Selector(string name, int x, Action<int> choose)
    {
        var list = new OptionButton
        {
            Name = name, Position = new(x, 117), Size = new(208, 38),
            FitToLongestItem = false, ClipText = true
        };
        list.AddThemeFontOverride("font", bold);
        list.AddThemeFontSizeOverride("font_size", 15);
        list.ItemSelected += index => choose((int)index);
        AddChild(list);
        return list;
    }

    private void PopulateRoles()
    {
        roles.Clear();
        roles.AddItem("Исследователь");
        foreach (var actor in Actors) roles.AddItem($"Актор  /  {actor.Actor}");
        PopulateUnits();
    }

    private void PopulateUnits()
    {
        units.Clear();
        if (role == 0)
            foreach (var actor in Actors) units.AddItem($"{actor.Vehicle}   /   {actor.Side}");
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
        if (button is OptionButton) box.ContentMarginLeft = box.ContentMarginRight = 12;
        box.SetCornerRadiusAll(6);
        button.AddThemeStyleboxOverride("normal", box);
        var hover = (StyleBoxFlat)box.Duplicate();
        hover.BgColor = background.Lerp(foreground, 0.12f);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", hover);
        foreach (string name in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color" })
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

    private void ShowWorkshop(bool prepare = false)
    {
        if (workshop == null)
        {
            var panel = new Workshop();
            AddChild(panel);
            try
            {
                panel.Initialize(catalogJson, cutReturnUs);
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
        if (prepare) workshop.Prepare(episode.Terrain.MapId);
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
        string actor = Selected.Actor;
        if (episode.Terrain.MapId != next.Terrain.MapId) relief = Relief.Render(next.Terrain, MapSize);
        legend = false;
        episode = next;
        stationSigns.Clear();
        selected = Array.FindIndex(Actors, a => a.Actor == actor);
        if (selected < 0) selected = role = 0;
        if (role != 0) role = selected + 1;
        PopulateRoles();
        episode.Paused = true;
        ResetFeed();
    }

    private void ChangeRole(int index)
    {
        role = index;
        if (role > 0) selected = role - 1;
        PopulateUnits();
        ResetFeed();
    }

    private void Select(int index)
    {
        if (role != 0) return;
        selected = index;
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
            case Key.Escape when legend: legend = false; RefreshControls(); break;
            case Key.K when role == 0: contours = !contours; RefreshControls(); break;
            case Key.Space: Play(); break;
            case Key.F2: ShowWorkshop(); break;
            case Key.F3: ShowWorkshop(true); break;
            case Key.F5: Save(); break;
            case Key.F9: LoadBattle(); break;
            case >= Key.Key1 and <= Key.Key9:
                int index = (int)(key.Keycode - Key.Key1);
                if (index <= Actors.Length) ChangeRole(index);
                break;
            case Key.Left: Select((selected + Actors.Length - 1) % Actors.Length); break;
            case Key.Right: Select((selected + 1) % Actors.Length); break;
            case Key.Up: SetSpeed(Math.Min(8, 2 * (int)episode.Speed)); break;
            case Key.Down: SetSpeed(Math.Max(1, (int)episode.Speed / 2)); break;
            default: return;
        }
        GetViewport().SetInputAsHandled();
    }

    public override void _GuiInput(InputEvent input)
    {
        if (legend || role != 0 || input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click)
            return;
        var nearest = episode.Machines.MinBy(m => click.Position.DistanceSquaredTo(Pixel(m.Pose.Position)));
        if (nearest != null && click.Position.DistanceTo(Pixel(nearest.Pose.Position)) < 30)
            Select(Array.FindIndex(Actors, a => a.Vehicle == nearest.Vehicle));
    }

    private void RefreshControls()
    {
        play.Text = episode.Finished ? "Ещё раз" : !episode.Paused ? "Пауза" :
            episode.NowUs == 0 ? "Начать бой" : "Продолжить";
        for (int i = 0; i < speeds.Length; i++)
            Paint(speeds[i], episode.Speed == (1 << i) ? Mint : new("34494a"), episode.Speed == (1 << i) ? Ink : Colors.White);
        roles.Select(role);
        Paint(roles, Ink, Colors.White);
        units.Visible = role == 0;
        if (role == 0)
        {
            units.Select(selected);
            Paint(units, Team(selected), Colors.White);
        }
        RefreshLayers();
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
            feed.AddText((item.Kind == "start" ? episode.Terrain.Name : item.Source) + "   ");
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
            DrawPolyline([new(14, 36 + 8 * row), new(30, 23 + 8 * row), new(46, 36 + 8 * row)], Mint, 3, true);
        Text(55, 46, "НРТК", 21, Colors.White, true);

        string status = episode.Finished ? "Итог" : episode.Paused ? "Пауза" : "Идёт бой";
        Text(377, 30, status, 14, Mint, true);
        Text(377, 57, $"{episode.NowUs / 1e6:00.0} / {episode.Scenario.DurationUs / 1e6:0} с", 18, Colors.White, true);
        DrawRect(new Rect2(0, 73, 1160f * episode.NowUs / episode.Scenario.DurationUs, 3), Mint);

        ActorView? view = role == 0 ? null : episode.View(Selected.Actor);
        DrawMap(view);
        Text(708, 105, "ПРЕДСТАВЛЕНИЕ", 13, Muted, true);
        Text(928, 105, "МАШИНА   /   СТОРОНА", 13, Muted, true);
        RuleAt(166);
        if (view == null)
        {
            var machines = episode.Machines;
            DrawWorld(machines);
            Machine machine = machines.Single(m => m.Vehicle == Selected.Vehicle);
            Text(708, 191, $"{(Selected.Local ? "На борту" : "Оператор")}   ·   {Selected.Actor}", 15, Muted);
            if (episode.CutReturnUs != null) Text(932, 191, $"Разрыв · {Actors[0].Vehicle}", 14, Red, true);
            Text(708, 218, PositionText(machine.Pose) + HeightText(machine.Z), 17, Ink, true);
            if (machine.Flight is { } flight) FlightLine(flight);
            else Text(708, 245, episode.Scenario.GridPowerAvailable ?
                "Электросеть доступна" : "Внешняя электросеть недоступна", 14, Muted);
            Metrics(machine.HasBattery, machine.EnergyUj, machine.HasPayload, machine.Charges,
                machine.Drive, machine.Camera, machine.Payload, machine.Durability);
            if (machine.HasPayload) Text(708, 372, $"Прочность нагрузки   {machine.Durability:0.0}", 15, Ink, true);
        }
        else
        {
            DrawEstimates(view);
            Text(928, 141, $"{Selected.Vehicle}   /   {Selected.Side}", 16, Team(selected), true);
            if (view.Self is { } self)
            {
                string state = Stale(self.SampleUs) ? "Устарело" : "Телеметрия";
                string age = $"{state}   ·   {Age(self.SampleUs)} назад";
                long? time = PositionTime(self);
                if (!self.NavigationAvailable && time != null) age += $"   ·   Позиция {Age(time.Value)} назад";
                Text(708, 191, age, 14, Stale(self.SampleUs) ? Red : Muted);
                if (time is { } sample)
                {
                    string mark = episode.Terrain.Contains(self.Pose.Position) ? "" : "Вне карты  ·  ";
                    Text(708, 218, $"{mark}{PositionText(self.Pose)}{HeightText(self.AltitudeM)} ±{Measure(self.ErrorM)} м",
                        15, !self.NavigationAvailable || Stale(sample) ? Red : Ink, true);
                }
                else Text(708, 218, "Положение неизвестно", 15, Muted);
                if (self.Flight is { } flight) FlightLine(flight);
                Metrics(self.HasBattery, self.EnergyUj, self.HasPayload, self.Charges, self.Drive, self.Camera, self.Payload);
            }
            else Text(708, 273, "Ожидание первой телеметрии", 18, Muted);
            if (view.Observations.Count > 0)
                Text(1026, 373, $"Отчёты ({view.Observations.Count}) ↖", 14, Teal);
            if (view.Contact is { } c)
            {
                string mark = episode.Terrain.Contains(c.Estimate) ? "Отметка" : "Отметка вне карты";
                Text(708, 373, $"{mark} · ±{Measure(c.ErrorM)} м · {Age(c.SampleUs)} назад",
                    14, Stale(c.SampleUs) ? Red : Ink, true);
            }
            else Text(708, 373, view.Observations.Count == 0 ? "Нет наблюдений" : "Без координат", 14, Ink);
        }

        if (legend) DrawLegend();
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
            var goal = episode.Scenario.Goals.Single(g => g.Side == Selected.Side);
            string objective = view == null && goal.Vehicles != null
                ? $"Цель стороны «{goal.Side}»   ·   {string.Join(", ", goal.Vehicles)}" : "Задача стороны к концу боя";
            DrawString(bold, new(722, 415), objective, width: 400, fontSize: 15, modulate: Ink);
            string requirement = goal.Function switch
            {
                FunctionKind.Drive => "рабочим приводом",
                FunctionKind.Camera => "рабочим датчиком",
                FunctionKind.Payload => "доступной нагрузкой",
                FunctionKind.Controller => "рабочим контроллером",
                FunctionKind.Radio => "доступной связью",
                _ => throw new InvalidOperationException()
            };
            if (view != null && goal.Vehicles != null)
                Text(722, 439, $"В зоне — назначенная машина с {requirement}", 14, Ink);
            else Text(722, 439, $"Сохранить в зоне машину с {requirement}", 15, Ink);
        }
        Text(708, 495, "Журнал боя", 21, Ink, true);
        RuleAt(507);
        if (feed.GetTotalCharacterCount() == 0)
            Text(708, 545, "Событий пока нет", 15, Muted);
    }

    private void FlightLine(FlightStatus flight)
    {
        string state = flight switch
        {
            { Progress: { } progress } => $"Переход {progress:0%}",
            { Interrupted: { } stop } => $"Переход прерван · {stop.Progress:0%}",
            { Rolling: true } => "Пробег",
            { Landed: true } => "Посадка",
            { Mode: AirMode.Hover } => "Висение",
            { Mode: AirMode.Wing } => "Самолётный режим",
            { Active: LaunchAction.Runway } => "Разбег",
            { Active: LaunchAction.Guide } => "Направляющая",
            { Carrier: { } carrier } => $"На борту · {carrier}",
            _ => "Вне режима полёта"
        };
        Text(708, 245, $"{state}   ·   {flight.Speed:0.0} м/с   ·   По высоте {flight.Climb:+0.0;-0.0;0.0} м/с", 14, Muted);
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
        Text(708, 345, $"Привод   {(drive ? "работает" : "недоступен")}       Датчик   {(camera ? "работает" : "недоступна")}", 15, Ink);
    }
}
