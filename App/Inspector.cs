using Godot;

namespace Nrtk;

public partial class Battle
{
    private static readonly Color Ink = new("182c2d"), Muted = new("586a68"), Rule = new("d7ddd6");
    private static readonly Color Teal = new("006e70"), Red = new("b5482b"), Mint = new("a6e6cb");
    private bool FirstSide(int index) => view != null || Actors[index].Side == Actors[0].Side;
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
    private ActorProfile Selected => Actors[role == 0 ? selected : role - 1];
    private static (string Title, string Marker) PayloadState(bool present, bool available, int charges, double? durability = null) =>
        !present ? ("Нет на борту", " · без нагрузки") : available ? ("Доступна", "") :
        durability == 0 ? ("Повреждена", " · урон") :
        charges == 0 ? ("Нет зарядов", " · нет зарядов") : ("Недоступна", " · отказ");

    private bool Stale(long sample) => episode.NowUs - sample >= (view == null ? Selected.MaxAgeUs : view.Assignment!.MaxAgeUs);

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
        roles.TooltipText = "1 — исследователь, 2–9 — первые восемь акторов, PgUp и PgDn — все роли";
        units.TooltipText = "Выбор машины · ← и → или щелчок по карте";
        SetupDesk();
        PopulateRoles();
        nodes = MakeButton("Узлы", 864, 496, 106, 32, () => ShowNodes());
        Paint(nodes, Teal, Colors.White);
        nodes.TooltipText = "Оборудование выбранной машины · Пауза";
        MapControls();
        filter = MakeButton("Все события", 982, 496, 154, 32, () =>
        {
            detailed = !detailed;
            ResetFeed();
        });
        filter.TooltipText = "Показать или скрыть передачу данных и повседневные измерения";
        Paint(filter, new("e0ebe5"), Ink);
        feed = new RichTextLabel
        {
            Name = "Journal", Position = new(708, 540), Size = new(434, 178),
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
        ReadDesk();
        units.Clear();
        foreach (var row in roster) units.AddItem($"{row.Vehicle}   /   {row.Side}");
        if (view != null) selected = Array.FindIndex(roster, row => row.Vehicle == view.Assignment!.Vehicle);
        BuildList();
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
        if (button is OptionButton || button.Alignment == HorizontalAlignment.Left)
            box.ContentMarginLeft = box.ContentMarginRight = 12;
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
        page = Page.Card;
        PopulateRoles();
        episode.Paused = true;
        ResetFeed();
    }

    private void ChangeRole(int index)
    {
        if (role != 0 && index == 0) selected = role - 1;
        role = index;
        PopulateUnits();
        ResetFeed();
    }

    private void Select(int index)
    {
        selected = index;
        ShowPage(Page.Card);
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
            case Key.Pageup: ChangeRole((role + Actors.Length) % (Actors.Length + 1)); break;
            case Key.Pagedown: ChangeRole((role + 1) % (Actors.Length + 1)); break;
            case Key.Left: Select((selected + roster.Length - 1) % roster.Length); break;
            case Key.Right: Select((selected + 1) % roster.Length); break;
            case Key.Up: SetSpeed(Math.Min(8, 2 * (int)episode.Speed)); break;
            case Key.Down: SetSpeed(Math.Max(1, (int)episode.Speed / 2)); break;
            default: return;
        }
        GetViewport().SetInputAsHandled();
    }

    public override void _GuiInput(InputEvent input)
    {
        if (legend || input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click ||
            !new Rect2(Origin, Vector2.One * MapSize).HasPoint(click.Position)) return;
        float distance = 30;
        int nearest = -1;
        for (int i = 0; i < roster.Length; i++)
        {
            if (roster[i].Position is not { } p || !episode.Terrain.Contains(p)) continue;
            float gap = click.Position.DistanceTo(Pixel(p));
            if (gap < distance) (distance, nearest) = (gap, i);
        }
        if (nearest >= 0) Select(nearest);
    }

    private void RefreshControls()
    {
        play.Text = episode.Finished ? "Ещё раз" : !episode.Paused ? "Пауза" :
            episode.NowUs == 0 ? "Начать бой" : "Продолжить";
        for (int i = 0; i < speeds.Length; i++)
            Paint(speeds[i], episode.Speed == (1 << i) ? Mint : new("34494a"), episode.Speed == (1 << i) ? Ink : Colors.White);
        roles.Select(role);
        Paint(roles, Ink, Colors.White);
        units.Select(selected);
        Paint(units, Team(selected), Colors.White);
        RefreshLayers();
        nodes.Visible = role == 0;
        DeskControls();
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
        ReadDesk();
        UpdatePage();
        var entries = view == null ? episode.Events : episode.EventsFor(view.Actor);
        while (printed < entries.Count)
        {
            Entry item = entries[printed++];
            if (!detailed && (item.Kind is "queued" or "sending" or "sent" or "received" or "telemetry"
                || item.Kind == "sample" && item.TimeUs > 0))
                continue;
            feed.PushColor(Muted);
            feed.AddText($"{item.TimeUs / 1e6:00.000}   ");
            feed.Pop();
            int source = view != null ? -1 : Array.FindIndex(Actors, a => a.Actor == item.Source || a.Vehicle == item.Source);
            feed.PushColor(source < 0 ? Ink : Team(source));
            feed.AddText((item.Kind == "start" ? episode.Terrain.Name : item.Source) + "   ");
            feed.Pop();
            if (view == null && item.Kind is ("mail" or "board-received") &&
                item.Audience is { } recipient && recipient != item.Source)
                feed.AddText($"→ {recipient}   ");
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

        DrawMap(view);
        if (view == null) DrawWorld(machines);
        else DrawEstimates(view);
        if (legend) DrawLegend();
        Text(708, 105, "ПРЕДСТАВЛЕНИЕ", 13, Muted, true);
        Text(928, 105, "МАШИНА   /   СТОРОНА", 13, Muted, true);
        Text(708, 519, "Журнал боя", 21, Ink, true);
        RuleAt(532);
        if (feed.GetTotalCharacterCount() == 0)
            Text(708, 565, "Событий пока нет", 15, Muted);
        RuleAt(725);
        DrawCircle(new(713, 743), 4, Teal);
        Text(726, 748, "Сеанс   ·   Интерфейс подключён к локальной модели", 14, Muted);
    }

    private static string FlightLine(FlightStatus flight)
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
        return $"{state}   ·   {flight.Speed:0.0} м/с   ·   По высоте {flight.Climb:+0.0;-0.0;0.0} м/с";
    }

    private void RuleAt(int y) => DrawLine(new(708, y), new(1136, y), Rule);

    private string Age(long sampleUs) => $"{(episode.NowUs - sampleUs) / 1e6:0.0} с";

    private static string Measure(double meters) =>
        Math.Abs(meters) < 10_000 ? $"{meters:0.0}" : $"{meters:g4}";

    private static string PositionText(Point point) =>
        $"X {Measure(point.X)}   Y {Measure(point.Y)} м";
}
