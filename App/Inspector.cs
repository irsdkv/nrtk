using Godot;

namespace Nrtk;

public partial class Battle
{
    private static readonly Color Ink = AtlasUi.Ink, Muted = AtlasUi.Muted, Rule = AtlasUi.Rule;
    private static readonly Color Teal = AtlasUi.Teal, Red = AtlasUi.Rust, Mint = new("a6e6cb");
    private IEnumerable<string> TeamSides => episode.Scenario.Goals.Select(g => g.Side);
    private Color Team(int index) => TeamSymbols.Color(roster[index].Side, TeamSides);
    private const int FastSpeed = 32;
    private static readonly int[] SpeedOptions = [1, 2, 4, 8, FastSpeed];
    private readonly Button[] speeds = new Button[SpeedOptions.Length];
    private bool FastComparison => episode.Cycle.Mode == DecisionMode.Comparison &&
        episode.Scenario.DurationUs >= 3_600_000_000;
    private OptionButton roles = null!, units = null!;
    private Button play = null!, filter = null!, sideOverview = null!;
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
        !present ? ("Нет на борту", " · без модуля нагрузки") : available ? ("исправен", "") :
        durability == 0 ? ("повреждён", " · модуль нагрузки повреждён") :
        charges == 0 ? ("нет зарядов", " · нет зарядов") : ("недоступен", " · модуль нагрузки недоступен");

    private bool Stale(long sample, ActorView? recipient = null) =>
        (recipient ?? view)?.Assignment is { } assignment && episode.NowUs - sample >= assignment.MaxAgeUs;

    private void SetupWindow()
    {
        GetWindow().MinSize = new(928, 608);
        bold = AtlasUi.Bold;
        relief = Relief.Render(episode.Terrain, MapSize);
        saveStatus = AtlasUi.Text("", 14, Mint, true);
        saveStatus.Name = "SaveStatus";
        saveStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        AddChild(AtlasUi.Header(AtlasPage.Session, Navigate, null, saveStatus));
        ShowSaveStatus();
        sideOverview = MakeButton("Обзор стороны", 780, 12, 130, 40, ShowSideOverview);
        sideOverview.Name = "SideOverview";
        sideOverview.TooltipText = "Общая карта, публикации и складской учёт · Пауза";
        Paint(sideOverview, AtlasUi.Deep, AtlasUi.White);
        play = MakeButton("Старт", 318, 83, 154, 42, Play);
        play.Name = "Play";
        Paint(play, Teal, AtlasUi.White);
        for (int i = 0; i < speeds.Length; i++)
        {
            int index = i;
            string title = SpeedOptions[i] == FastSpeed ? $"до {FastSpeed}×" : $"{SpeedOptions[i]}×";
            speeds[i] = MakeButton(title, 486, 83, 41, 42, () => SelectSpeed(index));
        }
        speeds[^1].TooltipText = "В режиме сравнения ждём все ответы. При высокой нагрузке бой идёт медленнее.";
        var restart = MakeButton("Сначала", 677, 83, 98, 42, Restart);
        restart.TooltipText = "Вернуть исходные условия на паузе. Файл F5 не изменится.\n" +
            "Если нужны внешние программы, подключите их заново.";
        Paint(restart, AtlasUi.Pale, Ink);
        var save = MakeButton("Сохранить", 785, 83, 111, 42, Save);
        var load = MakeButton("Загрузить", 906, 83, 106, 42, LoadBattle);
        save.TooltipText = "Записать бой поверх предыдущего сохранения · F5";
        load.TooltipText = "Открыть сохранённый бой на паузе · F9";
        Paint(save, AtlasUi.Deep, AtlasUi.White);
        Paint(load, AtlasUi.Pale, Ink);
        notice = new Label
        {
            Position = new(30, 659), Size = new(580, 64), Visible = false, ClipText = true,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        AddChild(notice);
        hideNotice = new Godot.Timer { OneShot = true };
        hideNotice.Timeout += notice.Hide;
        AddChild(hideNotice);
        roles = Selector("Roles", 742, ChangeRole);
        units = Selector("Units", 946, index =>
            Select(index, page == Page.Messages && view != null ? Page.Messages : Page.Guide));
        roles.TextOverrunBehavior = units.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        SetupDesk();
        PopulateRoles();
        nodes = MakeButton("", 742, 485, 398, 40, () => ShowNodes());
        Paint(nodes, Teal, Colors.White);
        instructions = MakeButton("Вводные", 742, 485, 398, 40, ShowBriefing);
        instructions.Name = "Instructions";
        instructions.ClipText = true;
        Paint(instructions, Teal, Colors.White);
        instructions.TooltipText = "Задачи, назначения, устав и указание выбранному актору · Пауза";
        MapControls();
        mapCanvas.VisibilityChanged += ResetHover;
        filter = MakeButton("Все", 1028, 537, 112, 32, () =>
        {
            detailed = !detailed;
            Browse(0);
            RefreshControls();
        });
        Paint(filter, AtlasUi.Pale, Ink);
        older = MakeButton("‹", 848, 537, 34, 32, () => Browse(start));
        newer = MakeButton("›", 888, 537, 34, 32, () => Browse(stop + PageSize));
        latest = MakeButton("В конец", 928, 537, 88, 32, ResetFeed);
        latest.AddThemeFontSizeOverride("font_size", 13);
        older.TooltipText = "Предыдущие события";
        newer.TooltipText = "Следующие события";
        foreach (var button in new[] { older, newer, latest }) Paint(button, AtlasUi.Pale, Ink);
        feed = new RichTextLabel
        {
            Name = "Journal", Position = new(742, 578), Size = new(398, 130),
            ScrollFollowing = true, SelectionEnabled = true, AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        feed.AddThemeFontOverride("normal_font", AtlasUi.Body);
        feed.AddThemeFontSizeOverride("normal_font_size", 15);
        feed.AddThemeColorOverride("default_color", Ink);
        StyleTextSelection(feed);
        feed.AddThemeConstantOverride("line_separation", 4);
        AddChild(feed);
        SetupRecent();
        SetupSession();
        ResetFeed();
    }

    private OptionButton Selector(string name, int x, Action<int> choose)
    {
        var list = new OptionButton
        {
            Name = name, Position = new(x, 257), Size = new(194, 37),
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
            roles.AddItem(profile == null ? "Исследователь" : $"{profile.Actor}  /  {TeamPresentation.Name(profile.Side)}");
        PopulateUnits(null);
    }

    // Godot keeps the previous tooltip open under a stationary pointer.
    private void ResetHover()
    {
        var viewport = GetViewport();
        if (viewport.GuiGetHoveredControl() == null) return;
        viewport.NotifyMouseExited();
        viewport.NotifyMouseEntered();
    }

    private void PopulateUnits(string? vehicle)
    {
        ResetHover();
        checkedThrough = 0;
        shift = null;
        answered = null;
        ReadDesk();
        FillUnits(vehicle);
    }

    private void FillUnits(string? vehicle)
    {
        units.Clear();
        foreach (var row in roster) units.AddItem($"{row.Vehicle}   /   {TeamPresentation.Name(row.Side)}");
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
        AtlasUi.Paint(button, background, foreground);
        if (button is OptionButton || button.Alignment == HorizontalAlignment.Left)
            foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled" })
            {
                var box = button.GetThemeStylebox(state);
                box.ContentMarginLeft = box.ContentMarginRight = 10;
            }
    }

    private void Play()
    {
        if (episode.Finished)
        {
            Restart();
            if (episode.Finished) return;
        }
        if (NeedsProgram || episode.Cycle.TechnicalPause)
        {
            ShowSession();
            return;
        }
        episode.Paused = !episode.Paused;
        if (saveRequested) SavePending();
        RefreshControls();
    }

    private void SelectSpeed(int index)
    {
        if (index < 0 || index >= SpeedOptions.Length || SpeedOptions[index] == FastSpeed && !FastComparison) return;
        episode.Speed = SpeedOptions[index];
        RefreshControls();
    }

    private void RefreshSpeeds()
    {
        int width = FastComparison ? 30 : 41;
        for (int i = 0; i < speeds.Length; i++)
        {
            bool fast = SpeedOptions[i] == FastSpeed;
            var button = speeds[i];
            button.Visible = !fast || FastComparison;
            button.Position = new(486 + i * (width + 1), 83);
            button.Size = new(fast ? 60 : width, 42);
            bool active = episode.Speed == SpeedOptions[i];
            AtlasUi.Paint(button, active ? AtlasUi.Deep : AtlasUi.Pale, active ? AtlasUi.White : Ink, 2);
        }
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

    private void Restart() =>
        ConfirmReplacement(() => Open(episode.Restart(), actor: view?.Actor), Replacement.Restart);

    private bool Open(Episode next, Dictionary<string, LocalProgram>? prepared = null, string? actor = null)
    {
        if (!next.Finished && next.UnverifiedOpponent)
        {
            next.Dispose();
            ExplainNavigation("Нельзя проверить исходную программу другой стороны. Подготовьте новый бой.");
            return false;
        }
        next.Paused = true;
        if (episode == null)
        {
            Install(next, prepared);
            SetupWindow();
        }
        else
        {
            if (episode.Terrain.MapId != next.Terrain.MapId) relief = Relief.Render(next.Terrain, MapSize);
            legend = false;
            ResetMap();
            Install(next, prepared);
            stationSigns.Clear();
            page = Page.Guide;
            PopulateRoles(actor);
            ResetFeed();
        }
        ReturnToMap();
        return true;
    }

    private void ChangeRole(int index)
    {
        if ((uint)index >= (uint)perspectives.Length || index == role) return;
        string? vehicle = perspectives[index] == null && roster.Length > 0 ? Selected.Vehicle : null;
        role = index;
        page = Page.Guide;
        PopulateUnits(vehicle);
        ResetFeed();
    }

    private void Select(int index, Page next = Page.Guide)
    {
        if ((uint)index >= (uint)roster.Length) return;
        if (index != selected) ResetHover();
        selected = index;
        ShowPage(next);
    }

    public override void _Input(InputEvent input)
    {
        if (workshop?.Visible == true) return;
        if (home?.Visible == true)
        {
            if (input is not InputEventKey { Pressed: true, Echo: false } navigation) return;
            switch (navigation.Keycode)
            {
                case Key.F2: ShowWorkshop(); break;
                case Key.F3: ShowWorkshop(true); break;
                case Key.F9: LoadBattle(); break;
                case Key.Escape when HasSession: ReturnToMap(); break;
                default: return;
            }
            GetViewport().SetInputAsHandled();
            return;
        }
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
        if (key.Keycode is Key.Up or Key.Down or Key.Pageup or Key.Pagedown &&
            GetViewport().GuiGetFocusOwner() is RichTextLabel text && text.GetVScrollBar().IsVisibleInTree()) return;
        switch (key.Keycode)
        {
            case Key.Escape when legend: legend = false; RefreshControls(); break;
            case Key.K when view == null: contours = !contours; RefreshControls(); break;
            case Key.Escape when page == Page.Event: ShowPage(Page.Guide); break;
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
            case Key.Up: SelectSpeed(Array.IndexOf(SpeedOptions, (int)episode.Speed) + 1); break;
            case Key.Down: SelectSpeed(Array.IndexOf(SpeedOptions, (int)episode.Speed) - 1); break;
            default: return;
        }
        GetViewport().SetInputAsHandled();
    }

    public override void _GuiInput(InputEvent input)
    {
        if (home?.Visible == true || sheet != null || workshop?.Visible == true || diagnostics != null || legend) return;
        MapInput(input);
    }

    private static void SelectIdentity(OptionButton list, int index, string? name, string hint)
    {
        list.Select(index);
        string full = list.GetItemText(index);
        list.Text = name ?? full;
        list.TooltipText = $"{full}\n{hint}";
    }

    private void RefreshControls()
    {
        sideOverview.Visible = episode.PlayerSide == null;
        results.Disabled = !episode.Finished;
        UpdatePlay();
        RefreshSpeeds();
        SelectIdentity(roles, role, perspectives[role]?.Actor,
            "1–9 — выбор из списка, PgUp и PgDn — все доступные представления");
        Paint(roles, Ink, Colors.White);
        SelectIdentity(units, selected, roster.Length == 0 ? null : Selected.Vehicle,
            "Выбор машины · ← и → или щелчок по карте");
        Paint(units, roster.Length == 0 ? Muted : Team(selected), Colors.White);
        RefreshLayers();
        nodes.Visible = view == null && roster.Length > 0;
        instructions.Visible = view != null;
        if (view != null)
            instructions.Text = episode.Finished || !perspectives[role]!.Program.AcceptsText
                ? $"Вводные   ·   {view.Actor}" : (view.Brief.Directive == null ? "Дать указание" : "Изменить указание") + $"   ·   {view.Actor}";
        UpdateObjective();
        UpdateSession();
        DeskControls();
        filter.Text = detailed ? "Кратко" : "Все записи";
        filter.TooltipText = detailed ? "Вернуться к сводке событий" :
            "Полный журнал открывается с конца.\nНажмите на событие, чтобы открыть запись.\n" +
            "Последние полученные наблюдения можно посмотреть в «Сообщениях».";
        QueueRedraw();
    }

    private void UpdatePlay()
    {
        bool running = !episode.Paused && !episode.Finished;
        nodes.Text = running ? "Узлы и диагностика · бой останется на паузе" : "Узлы и диагностика";
        nodes.TooltipText = running
            ? "Открытие диагностики поставит бой на паузу. Вернувшись к карте, нажмите «Продолжить»."
            : "Оборудование выбранной машины";
        if (episode.Finished)
        {
            bool reconnect = episode.Scenario.Actors.Any(a => a.Program.External);
            play.Text = reconnect ? "Повторить бой" : "Повторить сразу";
            play.TooltipText = (reconnect
                ? "Пробел · повторить бой. Для запуска заново подключите внешние программы."
                : "Пробел · сразу запустить бой с исходными условиями.") + "\nФайл F5 не изменится.";
            return;
        }
        play.TooltipText = "Запуск и пауза · Пробел";
        play.Text = NeedsProgram ? "Подключить" :
            episode.Cycle.TechnicalPause ? "Восстановить" : !episode.Paused ? "Пауза" :
            episode.NowUs == 0 ? "Начать бой" : "Продолжить";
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
        var brief = view?.Brief;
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
        ReadShift();
        ReadAnswers();
        UpdatePage();
        UpdateFeed();
        if (episode.Finished || brief?.DirectiveRevision != view?.Brief.DirectiveRevision ||
            view is { Objective: null } && brief?.Tasks != view.Brief.Tasks) RefreshControls();
        else if (view == null ? episode.Scenario.Contest != null : view.Objective?.Contest != null) UpdateObjective();
        QueueRedraw();
    }

    private void UpdateFeed()
    {
        var entries = Entries;
        if (printed == 0) ClearRecent();
        if (!detailed)
        {
            UpdateRecent(entries);
            return;
        }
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
            feed.PushColor(Muted);
            feed.AddText($"{At(item.TimeUs)}    ");
            feed.Pop();
            int source = view != null ? -1 : Array.FindIndex(roster, row => row.Vehicle == item.Source);
            feed.PushColor(source < 0 ? Ink : Team(source));
            feed.AddText((item.Kind == "start" ? episode.Terrain.Name : JournalSource(item.Kind, item.Source)) + "   ");
            feed.Pop();
            if (view == null && item.Kind is ("mail" or "board-received" or "live") &&
                item.Audience is { } recipient && recipient != item.Source)
                feed.AddText($"→ {recipient}   ");
            WriteEvent(feed, item);
        }
    }

    private void WriteEvent(RichTextLabel output, Entry item)
    {
        string detail = item.Kind switch
        {
            "decision" => "Решение · " + item.Detail,
            "ack" or "task-request" => JournalDetail(item.Kind, item.Detail),
            "accepted" => "Принято · " + item.Detail,
            "refused" => "Отклонено · " + item.Detail,
            _ => item.Detail
        };
        if (detail.EndsWith(" с")) detail = detail[..^2] + "\u00a0с";
        output.AddText(detail + "\n");
        foreach (var request in RequestLines(item)) output.AddText(request + "\n");
        if (item.Live is { } slice)
            foreach (var observation in slice.Observations) output.AddText(Report(observation, logged: true) + "\n");
        if (item.Task is { } order) output.AddText(TaskOrderText(order, received: true) + "\n");
        if (item.Input is { } input && item.Decision is { } decision)
        {
            var brief = input.Brief;
            output.PushColor(Teal);
            output.AddText($"Цикл {decision.Cycle} · попытка {decision.Attempt} · вводные на {At(input.NowUs)}\n" +
                $"Устав №{brief.Charter.Revision} · {brief.Charter.Text}\n" +
                $"Указание №{brief.DirectiveRevision} · {brief.Directive?.Text ?? "нет"}" +
                (brief.Directive?.TaskId is { } id ? $" · задача {id}" : "") + "\n");
            foreach (var task in brief.Tasks) output.AddText(TaskDescription(task) + "\n");
            output.Pop();
        }
    }

    private void Text(float x, float y, string value, int size, Color color, bool strong = false) =>
        DrawString(strong ? bold : AtlasUi.Body, new(x, y), value, fontSize: size, modulate: color);

    private long BattleDurationUs => view?.Map?.DurationUs ?? episode.Scenario.DurationUs;
    private bool ShowElapsedClock => BattleDurationUs >= 1_000_000_000;
    private string ElapsedClock => AtlasUi.ElapsedClock(episode.NowUs - episode.NowUs % 1_000_000);

    public override void _Draw()
    {
        if (!HasSession || relief == null || sheet != null || home?.Visible == true || workshop?.Visible == true || diagnostics != null) return;
        DrawRect(new Rect2(0, 0, 1160, 760), AtlasUi.Paper);
        string status = episode.Finished ? "Бой завершён" : NeedsProgram || episode.Cycle.TechnicalPause ? "Тех. пауза" :
            episode.Paused ? "Бой на паузе" : episode.Cycle.Waiting ? "Ждём решения" : "Идёт бой";
        DrawString(AtlasUi.Display, new(20, 111), status, fontSize: episode.Cycle.Waiting ? 22 : 24, modulate: Ink);
        long budget = BattleDurationUs;
        if (ShowElapsedClock)
        {
            bool precise = episode.Paused || episode.Finished;
            DrawString(AtlasUi.Body, new(176, precise ? 96 : 109), $"Прошло {ElapsedClock}", HorizontalAlignment.Right, 129, 14, Ink);
            if (precise)
                DrawString(AtlasUi.Body, new(176, 116), Seconds(episode.NowUs), HorizontalAlignment.Right, 129, 14, Muted);
        }
        else
        {
            string clock = $"{episode.NowUs / 1e6:0.0} / {budget / 1e6:0.###} с";
            DrawString(AtlasUi.Body, new(176, 109), clock, HorizontalAlignment.Right, 129, 15, Ink);
        }
        DrawRect(new Rect2(20, 123, 285, 3), AtlasUi.Pale);
        DrawRect(new Rect2(20, 123, 285f * episode.NowUs / budget, 3), AtlasUi.Gold);

        mapCanvas.QueueRedraw();
        DrawRect(new Rect2(742, 142, 398, 86), new Color("f1e5be"));
        DrawRect(new Rect2(742, 142, 4, 86), AtlasUi.Gold);
        Text(742, 249, episode.PlayerSide == null ? "ПРЕДСТАВЛЕНИЕ" : "ЧЬИ СВЕДЕНИЯ", 13, Muted, true);
        Text(946, 249, "МАШИНА", 13, Muted, true);
        if (page == Page.Guide)
        {
            Text(742, 559, "События", 18, Ink, true);
            if (!detailed) Text(846, 558, "Нажмите на запись", 14, Muted);
            if (detailed ? printed == 0 : recent.Count == 0)
                Text(742, 604, printed == 0 ? "Событий пока нет" : "Подробности — в полных записях", 15, Muted);
        }
        DrawLine(new(742, 715), new(1140, 715), Rule);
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

    private string Age(long sampleUs) => $"{(episode.NowUs - sampleUs) / 1e6:0.0} с";

    private static string Measure(double meters) =>
        Math.Abs(meters) < 10_000 ? $"{meters:0.0}" : $"{meters:g4}";

    private static string PositionText(Point point) =>
        $"X {Measure(point.X)}   Y {Measure(point.Y)}\u00a0м";
}
