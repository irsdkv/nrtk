using Godot;

namespace Nrtk;

public partial class Battle
{
    private static readonly Color Ink = new("182c2d"), Muted = new("586a68"), Rule = new("d7ddd6");
    private static readonly Color Teal = new("006e70"), Red = new("b5482b"), Mint = new("a6e6cb");
    private bool FirstSide(int index) => view != null || roster[index].Side == episode.Scenario.Goals[0].Side;
    private Color Team(int index) => FirstSide(index) ? Teal : Red;
    private readonly Button[] speeds = new Button[4];
    private OptionButton roles = null!, units = null!;
    private Button play = null!, filter = null!;
    private RichTextLabel feed = null!;
    private Workshop? workshop;
    private Label notice = null!;
    private Godot.Timer hideNotice = null!;
    private Font bold = null!;
    private int role, selected;
    private ActorProfile?[] perspectives = [];
    private Button older = null!, newer = null!, latest = null!;
    private int printed, start, stop;
    private const int PageSize = 48;
    private bool detailed;
    private VehicleRow Selected => roster[selected];
    private static (string Title, string Marker) PayloadState(bool present, bool available, int charges, double? durability = null) =>
        !present ? ("Нет на борту", " · без нагрузки") : available ? ("Доступна", "") :
        durability == 0 ? ("Повреждена", " · урон") :
        charges == 0 ? ("Нет зарядов", " · нет зарядов") : ("Недоступна", " · отказ");

    private bool Stale(long sample) => episode.NowUs - sample >= (view?.Assignment?.MaxAgeUs ??
        episode.Scenario.Actors.FirstOrDefault(a => a.Vehicle == Selected.Vehicle)?.MaxAgeUs ?? long.MaxValue);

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
        roles.TooltipText = "1–9 — выбор из списка, PgUp и PgDn — все доступные представления";
        units.TooltipText = "Выбор машины · ← и → или щелчок по карте";
        SetupDesk();
        PopulateRoles();
        nodes = MakeButton("Узлы", 936, 496, 90, 32, () => ShowNodes());
        Paint(nodes, Teal, Colors.White);
        instructions = MakeButton("Вводные", 936, 496, 90, 32, ShowBriefing);
        Paint(instructions, Teal, Colors.White);
        instructions.TooltipText = "Задачи, назначения, устав и указание выбранному актору · Пауза";
        nodes.TooltipText = "Оборудование выбранной машины · Пауза";
        MapControls();
        filter = MakeButton("Все", 1033, 496, 103, 32, () =>
        {
            detailed = !detailed;
            Browse(stop);
            RefreshControls();
        });
        filter.TooltipText = "Показать или скрыть передачу данных, измерения и вводные решений";
        Paint(filter, new("e0ebe5"), Ink);
        older = MakeButton("‹", 786, 496, 33, 32, () => Browse(start));
        newer = MakeButton("›", 824, 496, 33, 32, () => Browse(stop + PageSize));
        latest = MakeButton("В конец", 862, 496, 68, 32, ResetFeed);
        latest.AddThemeFontSizeOverride("font_size", 13);
        older.TooltipText = "Предыдущие события";
        newer.TooltipText = "Следующие события";
        foreach (var button in new[] { older, newer, latest }) Paint(button, new("e0ebe5"), Ink);
        feed = new RichTextLabel
        {
            Name = "Journal", Position = new(708, 540), Size = new(434, 178),
            ScrollFollowing = true, SelectionEnabled = true, AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        feed.AddThemeFontSizeOverride("normal_font_size", 14);
        feed.AddThemeColorOverride("default_color", Ink);
        StyleTextSelection(feed);
        feed.AddThemeConstantOverride("line_separation", 4);
        AddChild(feed);
        SetupSession();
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

    private void PopulateRoles(string? actor = null)
    {
        perspectives = episode.PlayerSide is { } side
            ? [.. episode.Scenario.Actors.Where(a => a.Side == side)]
            : [null, .. episode.Scenario.Actors];
        role = Math.Max(0, Array.FindIndex(perspectives, a => a?.Actor == actor));
        roles.Clear();
        foreach (var profile in perspectives)
            roles.AddItem(profile == null ? "Исследователь" : $"{profile.Actor}  /  {profile.Side}");
        PopulateUnits(null);
    }

    private void PopulateUnits(string? vehicle)
    {
        ReadDesk();
        FillUnits(vehicle);
    }

    private void FillUnits(string? vehicle)
    {
        units.Clear();
        foreach (var row in roster) units.AddItem($"{row.Vehicle}   /   {row.Side}");
        units.Disabled = roster.Length == 0;
        if (units.Disabled) units.AddItem(view == null ? "Нет машин на карте" : "Нет источников");
        selected = Math.Max(0, Array.FindIndex(roster, r => r.Vehicle == (vehicle ?? view?.Assignment?.Vehicle)));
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

    private static void StyleTextSelection(Control text)
    {
        text.AddThemeColorOverride("font_selected_color", Ink);
        text.AddThemeColorOverride("selection_color", Mint);
    }

    private static void Paint(Button button, Color background, Color foreground)
    {
        var box = new StyleBoxFlat { BgColor = background };
        if (button is OptionButton || button.Alignment == HorizontalAlignment.Left)
            box.ContentMarginLeft = box.ContentMarginRight = 12;
        box.SetCornerRadiusAll(6);
        button.AddThemeStyleboxOverride("normal", box);
        var disabled = new StyleBoxFlat { BgColor = new("e5e8e4") };
        disabled.SetCornerRadiusAll(6);
        button.AddThemeStyleboxOverride("disabled", disabled);
        button.AddThemeColorOverride("font_disabled_color", Muted);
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
        if (NeedsProgram)
        {
            ShowSession();
            return;
        }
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
            panel.Started += (next, prepared) =>
            {
                ReturnToMap();
                Open(next, prepared);
                if (!next.Finished) return;
                try { Finish(); }
                catch (Exception error) { Fail(error); }
            };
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

    private void Open(Episode next, Dictionary<string, LocalProgram>? prepared = null)
    {
        notice.Hide();
        string? actor = view?.Actor;
        if (episode.Terrain.MapId != next.Terrain.MapId) relief = Relief.Render(next.Terrain, MapSize);
        legend = false;
        Install(next, prepared);
        stationSigns.Clear();
        page = Page.Card;
        PopulateRoles(actor);
        episode.Paused = true;
        ResetFeed();
    }

    private void ChangeRole(int index)
    {
        if ((uint)index >= (uint)perspectives.Length) return;
        string? vehicle = perspectives[index] == null && roster.Length > 0 ? Selected.Vehicle : null;
        role = index;
        PopulateUnits(vehicle);
        ResetFeed();
    }

    private void Select(int index)
    {
        if ((uint)index >= (uint)roster.Length) return;
        selected = index;
        ShowPage(Page.Card);
    }

    public override void _Input(InputEvent input)
    {
        if (workshop?.Visible == true) return;
        if (sheet != null || diagnostics != null)
        {
            if (input is InputEventKey { Pressed: true, Keycode: Key.Escape })
            {
                if (sheet != null) CloseSheet();
                else CloseNodes();
                GetViewport().SetInputAsHandled();
            }
            return;
        }
        if (input is not InputEventKey { Pressed: true, Echo: false } key) return;
        switch (key.Keycode)
        {
            case Key.Escape when legend: legend = false; RefreshControls(); break;
            case Key.K when view == null: contours = !contours; RefreshControls(); break;
            case Key.Space: Play(); break;
            case Key.F2: ShowWorkshop(); break;
            case Key.F3: ShowWorkshop(true); break;
            case Key.F5: Save(); break;
            case Key.R: ShowReserve(); break;
            case Key.F9: LoadBattle(); break;
            case >= Key.Key1 and <= Key.Key9:
                int index = (int)(key.Keycode - Key.Key1);
                ChangeRole(index);
                break;
            case Key.Pageup: ChangeRole((role + perspectives.Length - 1) % perspectives.Length); break;
            case Key.Pagedown: ChangeRole((role + 1) % perspectives.Length); break;
            case Key.Left when roster.Length > 0: Select((selected + roster.Length - 1) % roster.Length); break;
            case Key.Right when roster.Length > 0: Select((selected + 1) % roster.Length); break;
            case Key.Up: SetSpeed(Math.Min(8, 2 * (int)episode.Speed)); break;
            case Key.Down: SetSpeed(Math.Max(1, (int)episode.Speed / 2)); break;
            default: return;
        }
        GetViewport().SetInputAsHandled();
    }

    public override void _GuiInput(InputEvent input)
    {
        if (sheet != null || workshop?.Visible == true || diagnostics != null || legend ||
            input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click ||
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
        if (results != null) results.Visible = episode.Finished;
        play.Text = episode.Finished ? "Ещё раз" : NeedsProgram ? "Подключить" : !episode.Paused ? "Пауза" :
            episode.NowUs == 0 ? "Начать бой" : "Продолжить";
        for (int i = 0; i < speeds.Length; i++)
            Paint(speeds[i], episode.Speed == (1 << i) ? Mint : new("34494a"), episode.Speed == (1 << i) ? Ink : Colors.White);
        roles.Select(role);
        Paint(roles, Ink, Colors.White);
        units.Select(selected);
        Paint(units, roster.Length == 0 ? Muted : Team(selected), Colors.White);
        RefreshLayers();
        nodes.Visible = view == null && roster.Length > 0;
        instructions.Visible = view != null;
        DeskControls();
        filter.Text = detailed ? "Все" : "Главное";
        QueueRedraw();
    }

    private void ResetFeed()
    {
        start = stop = printed = 0;
        feed.Clear();
        RefreshControls();
        Refresh();
    }

    private IReadOnlyList<Entry> Entries => view == null ? episode.Events : episode.EventsFor(view.Actor);

    // A nonzero end pins a historical page while new events keep arriving.
    private void Browse(int end)
    {
        stop = end >= Entries.Count ? 0 : end;
        printed = 0;
        UpdateFeed();
        QueueRedraw();
    }

    private void Refresh()
    {
        if (sheet != null) return;
        var previous = roster;
        ReadDesk();
        if (previous.Length != roster.Length ||
            !previous.Select(r => r.Vehicle).SequenceEqual(roster.Select(r => r.Vehicle)))
        {
            int filterIndex = states.Selected;
            // The session sheet clears its projections, but the map stays paused.
            FillUnits(previous.Length > 0 ? previous[selected].Vehicle : roster.ElementAtOrDefault(selected)?.Vehicle);
            states.Select(filterIndex);
            RefreshControls();
        }
        UpdatePage();
        UpdateFeed();
        if (episode.Finished) RefreshControls();
        QueueRedraw();
    }

    private void UpdateFeed()
    {
        var entries = Entries;
        int end = stop == 0 ? entries.Count : stop;
        if (printed == 0 || end - start > 2 * PageSize)
        {
            start = printed = Math.Max(0, end - PageSize);
            feed.Clear();
        }
        older.Disabled = start == 0;
        newer.Disabled = latest.Disabled = stop == 0;
        while (printed < end)
        {
            Entry item = entries[printed++];
            if (!detailed && (item.Kind is "queued" or "sending" or "sent" or "received" or "telemetry"
                || item.Kind == "sample" && item.TimeUs > 0))
                continue;
            feed.PushColor(Muted);
            feed.AddText($"{item.TimeUs / 1e6:00.000}   ");
            feed.Pop();
            int source = view != null ? -1 : Array.FindIndex(roster, row => row.Vehicle == item.Source);
            feed.PushColor(source < 0 ? Ink : Team(source));
            feed.AddText((item.Kind == "start" ? episode.Terrain.Name : item.Source) + "   ");
            feed.Pop();
            if (view == null && item.Kind is ("mail" or "board-received" or "live") &&
                item.Audience is { } recipient && recipient != item.Source)
                feed.AddText($"→ {recipient}   ");
            string detail = item.Detail;
            if (detail.EndsWith(" с")) detail = detail[..^2] + "\u00a0с";
            feed.AddText(detail + "\n");
            if (!detailed) continue;
            if (item.Live is { } slice)
                foreach (var observation in slice.Observations) feed.AddText(Report(observation, logged: true) + "\n");
            if (item.Task is { } order)
            {
                string action = order.Operation switch
                {
                    TaskOperation.Assign => "Поставить", TaskOperation.Amend => "Изменить",
                    TaskOperation.Cancel => "Отменить", _ => "Завершить"
                };
                feed.AddText(action + (order.Text.Length == 0 ? "" : $" · {order.Text}") +
                    (order.Destination is { } point ? $" · {PositionText(point)}" : "") + "\n");
            }
            if (item.Input is { } input && item.Decision is { } decision)
            {
                var brief = input.Brief;
                feed.PushColor(Teal);
                feed.AddText($"Цикл {decision.Cycle} · попытка {decision.Attempt} · вводные на {At(input.NowUs)}\n" +
                    $"Устав №{brief.Charter.Revision} · {brief.Charter.Text}\n" +
                    $"Указание №{brief.DirectiveRevision} · {brief.Directive?.Text ?? "нет"}" +
                    (brief.Directive?.TaskId is { } id ? $" · задача {id}" : "") + "\n");
                foreach (var task in brief.Tasks) feed.AddText(TaskDescription(task) + "\n");
                feed.Pop();
            }
        }
    }

    private void Text(float x, float y, string value, int size, Color color, bool strong = false) =>
        DrawString(strong ? bold : ThemeDB.FallbackFont, new(x, y), value, fontSize: size, modulate: color);

    public override void _Draw()
    {
        if (relief == null || sheet != null) return;
        DrawRect(new Rect2(0, 0, 1160, 760), new Color("fbfaf6"));
        DrawRect(new Rect2(0, 0, 1160, 76), Ink);
        for (int row = 0; row < 3; row++)
            DrawPolyline([new(14, 36 + 8 * row), new(30, 23 + 8 * row), new(46, 36 + 8 * row)], Mint, 3, true);
        Text(55, 46, "НРТК", 21, Colors.White, true);

        string status = episode.Finished ? "Итог" : episode.Paused ? "Пауза" :
            episode.Cycle.TechnicalPause ? "Тех. пауза" : episode.Cycle.Waiting ? "Ждём группу" : "Идёт бой";
        Text(377, 30, status, 14, Mint, true);
        long seconds = episode.NowUs / 1_000_000;
        string clock = episode.Scenario.DurationUs < 1_000_000_000
            ? $"{episode.NowUs / 1e6:00.0} / {episode.Scenario.DurationUs / 1e6:0} с"
            : $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}";
        Text(377, 57, clock, 17, Colors.White, true);
        DrawRect(new Rect2(0, 73, 1160f * episode.NowUs / episode.Scenario.DurationUs, 3), Mint);

        DrawMap(view);
        if (view == null) DrawWorld(machines);
        else DrawEstimates(view);
        if (legend) DrawLegend();
        Text(708, 105, episode.PlayerSide == null ? "ИССЛЕДОВАНИЕ" : "ИГРА   /   АКТОР", 13, Muted, true);
        Text(928, 105, "МАШИНА   /   СТОРОНА", 13, Muted, true);
        Text(708, 518, "Журнал", 17, Ink, true);
        RuleAt(532);
        if (feed.GetTotalCharacterCount() == 0)
            Text(708, 565, printed == 0 ? "Событий пока нет" : "На странице нет главных событий", 15, Muted);
        RuleAt(725);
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
