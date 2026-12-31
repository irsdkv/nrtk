using Godot;

namespace Nrtk;

public partial class Battle
{
    private const int BattleBarHeight = 34, BattleContentTop = 38;
    private MenuButton battleSession = null!;
    private OptionButton battleSpeed = null!;
    private Label battleClock = null!;
    private Button battleFold = null!;
    private bool battleSidebarFolded, battleInputExpanded;

    // Panel providers own content and context; the shell owns their rectangles.
    private Control battleFeedHost = null!, battleInputHost = null!;
    private HBoxContainer battleVoiceMicHost = null!;
    private VBoxContainer battleVoiceReviewHost = null!;
    private Vector2 BattleShellSize => GetViewportRect().Size;
    private float BattleSidebarWidth => Math.Clamp(368 + (BattleShellSize.X - 1160) * .1f, 336, 400);
    private float BattleSidebarLeft => BattleShellSize.X - BattleSidebarWidth - 8;

    private void SetupBattleShell()
    {
        battleSession = new MenuButton { Name = "Session", Text = "Сеанс  ▾", Flat = false };
        battleSession.AddThemeFontOverride("font", AtlasUi.Bold);
        battleSession.AddThemeFontSizeOverride("font_size", 15);
        Paint(battleSession, AtlasUi.Deep, AtlasUi.White);
        AddChild(battleSession);
        var menu = battleSession.GetPopup();
        menu.AboutToPopup += RefreshBattleShell;
        menu.AddItem("Сохранить бой · F5", 0);
        menu.AddItem("Загрузить бой · F9", 1);
        menu.AddItem("Начать сначала…", 2);
        menu.AddSeparator();
        menu.AddItem("Программы и восстановление…", 3);
        menu.AddItem("Личный устав и задачи…", 11);
        menu.AddItem("Журнал командования…", 12);
        menu.AddItem("Резерв · R", 4);
        menu.AddSeparator();
        menu.AddItem("Первый бой", 5);
        menu.AddItem("Подготовка · F3", 6);
        menu.AddItem("Каталог", 7);
        menu.AddItem("Конструктор · F2", 8);
        menu.AddItem("Типы боя", 9);
        menu.AddSeparator();
        menu.AddItem("Итоги боя", 10);
        menu.IdPressed += id =>
        {
            switch (id)
            {
                case 0: Save(); break;
                case 1: LoadBattle(); break;
                case 2: Restart(); break;
                case 3: ShowSession(); break;
                case 11 when view != null && !battleInputReviewActive: ShowPersonalBriefing(); break;
                case 12 when episode.Scenario.CommandModel: ShowCommandTrace(); break;
                case 4: ShowReserve(); break;
                case 5: Navigate(AtlasPage.Home); break;
                case 6: Navigate(AtlasPage.Setup); break;
                case 7: Navigate(AtlasPage.Catalog); break;
                case 8: Navigate(AtlasPage.Constructor); break;
                case 9: Navigate(AtlasPage.Modes); break;
                case 10 when episode.Finished: ShowResults(); break;
            }
        };
        battleClock = AtlasUi.Place(this, AtlasUi.Text("", 14, Ink, true), 98, 3, 160, 28);
        battleClock.Name = "BattleClock";
        battleClock.ClipText = true;
        battleSpeed = new OptionButton { Name = "BattleSpeed", FitToLongestItem = false };
        battleSpeed.AddThemeFontOverride("font", AtlasUi.Bold);
        battleSpeed.AddThemeFontSizeOverride("font_size", 15);
        battleSpeed.AddThemeConstantOverride("modulate_arrow", 1);
        Paint(battleSpeed, AtlasUi.Pale, Ink);
        battleSpeed.ItemSelected += index => SelectSpeed(Array.IndexOf(SpeedOptions, battleSpeed.GetItemId((int)index)));
        AddChild(battleSpeed);
        battleFold = MakeButton("Карта", 1080, 8, 72, 32, ToggleBattleSidebar);
        battleFold.Name = "BattleSidebarToggle";
        Paint(battleFold, AtlasUi.Pale, Ink);
        battleFeedHost = new Control { Name = "BattleFeedHost", MouseFilter = MouseFilterEnum.Ignore };
        battleInputHost = new Control { Name = "BattleInputHost", MouseFilter = MouseFilterEnum.Ignore };
        battleVoiceMicHost = new HBoxContainer { Name = "BattleVoiceMicHost", MouseFilter = MouseFilterEnum.Ignore };
        battleVoiceReviewHost = new VBoxContainer { Name = "BattleVoiceReviewHost", MouseFilter = MouseFilterEnum.Ignore };
        AddChild(battleFeedHost);
        AddChild(battleInputHost);
        battleInputHost.AddChild(battleVoiceMicHost);
        battleInputHost.AddChild(battleVoiceReviewHost);
        GetViewport().SizeChanged += RefreshControls;
        RefreshBattleShell();
        SetupBattleFeed(battleFeedHost);
    }

    private void ToggleBattleSidebar()
    {
        battleSidebarFolded = !battleSidebarFolded;
        if (battleSidebarFolded)
        {
            deskExpanded = false;
            battleInputExpanded = false;
        }
        RefreshControls();
    }

    private void SetBattleInputExpanded(bool expanded)
    {
        battleInputExpanded = expanded;
        if (expanded) battleSidebarFolded = false;
        LayoutBattleShell();
    }

    private void RefreshBattleShell()
    {
        if (battleSession == null) return;
        RefreshBattleClock();
        battleSession.TooltipText = "Сохранение, загрузка, перезапуск и другие разделы\n" + saveStatus?.Text;
        var menu = battleSession.GetPopup();
        menu.SetItemDisabled(menu.GetItemIndex(10), !episode.Finished);
        int personal = menu.GetItemIndex(11);
        menu.SetItemText(personal, episode.Scenario.CommandModel ? "Обращение к командиру…" : "Личный устав и задачи…");
        menu.SetItemDisabled(personal, view == null || battleInputReviewActive);
        menu.SetItemTooltip(personal, battleInputReviewActive ? "Завершите запись и проверку голоса." :
            episode.Scenario.CommandModel ? "Вопрос, запрос доклада или приоритетное указание командиру своей стороны. Нижний черновик сохраняется." :
            "Постоянная инструкция и задачи участника, чьи сведения открыты. Нижний черновик сохраняется.");
        menu.SetItemDisabled(menu.GetItemIndex(12), !episode.Scenario.CommandModel);
        battleFold.Text = battleSidebarFolded ? "Панель" : "Карта";
        battleFold.TooltipText = battleSidebarFolded ? "Показать панель боя · Esc" : "Больше карты · свернуть панель боя";
        LayoutBattleShell();
    }

    private void RefreshBattleClock()
    {
        if (battleClock == null) return;
        string state = episode.Finished ? "Бой завершён" : NeedsProgram || episode.Cycle.TechnicalPause ? "Техническая пауза" :
            episode.Paused ? "На паузе" : episode.Cycle.Waiting ? "Ждём решения" : "Идёт бой";
        battleClock.Text = $"{HudClock(episode.NowUs)} / {HudClock(BattleDurationUs)}";
        battleClock.AccessibilityName = $"Прошло {HudClock(episode.NowUs)} из {HudClock(BattleDurationUs)}. {state}";
        battleClock.TooltipText = $"Прошло / срок боя\n{state}\n{GroupState()}";
    }

    private void LayoutBattleShell()
    {
        if (battleSession == null) return;
        float width = BattleShellSize.X, height = BattleShellSize.Y;
        if (deskExpanded) battleSidebarFolded = false;
        float side = BattleSidebarLeft, sideWidth = BattleSidebarWidth;
        void Place(Control control, float x, float y, float w, float h)
        {
            control.Position = new(x, y);
            control.Size = new(w, h);
        }
        Place(battleSession, 8, 3, 82, 28);
        Place(battleClock, 98, 3, 160, 28);
        Place(play, 266, 3, 128, 28);
        play.ClipText = true;
        Place(battleSpeed, 402, 3, 96, 28);
        float viewWidth = width - 936;
        Place(roles, 506, 3, viewWidth, 28);
        Place(voiceCommands, width - 422, 3, 116, 28);
        voiceCommands.Visible = true; // F4 already works in every permitted viewpoint.
        Place(sideOverview, width - 298, 3, 130, 28);
        Place(results, width - 298, 3, 130, 28);
        results.Visible = episode.Finished;
        sideOverview.Visible = !episode.Finished && episode.PlayerSide == null;
        sessionState.Hide(); // Phase is in the action and clock help, without a second text row.
        Place(battleFold, width - 80, 3, 72, 28);
        restartBattle.Hide();
        saveBattle.Hide();
        loadBattle.Hide();
        saveStatus?.Hide();

        float bottom = battleSidebarFolded ? 112 : 48;
        var map = new Rect2(8, BattleContentTop, battleSidebarFolded ? width - 16 : side - 16, height - BattleContentTop - 8 - bottom);
        if (mapFrame.Position != map.Position || mapCanvas.Size != map.Size) SetMapRect(map);
        Place(teamStrip, 8, height - bottom, map.Size.X - 120, 40);
        Place(allMachines, map.End.X - 112, height - bottom, 112, 40);
        foreach (var button in teamButtons) button.CustomMinimumSize = new(132, 36);
        Place(notice, map.Position.X + 12, map.End.Y - 80, map.Size.X - 24, 64);

        float inputHeight = battleInputExpanded ? 300 : 68;
        float feedTop = view == null && episode.PlayerSide == null && !episode.Finished && routeChoice == null ? 278 : 318;
        Place(battleFeedHost, side, feedTop, sideWidth, Math.Max(108, height - inputHeight - 16 - feedTop));
        battleFeedHost.Visible = !deskExpanded && !battleSidebarFolded;
        Place(battleInputHost, battleSidebarFolded ? 8 : side, height - inputHeight - 8,
            battleSidebarFolded ? width - 16 : sideWidth, inputHeight);
        Place(battleVoiceMicHost, 8, 16, 76, 36);
        Place(battleVoiceReviewHost, 8, 68, sideWidth - 16, 232);

        LayoutBattleSidebar();
        battleCommunication?.Layout();
        if (!battleSidebarFolded) return;
        foreach (var control in new Control[] { objective, hudPortrait, hudModel, hudEquipment, hudResources,
                     hudSource, hudFeedback, hudPrimary, hudGoalTask, hudDetails, routeAlternative,
                     panel, states, scroll, filter, older, newer, latest, feed, recentPanel, deskClose, units,
                     eventSource, eventStamp, backToEvents, newerEvent }.Concat(tabs))
            control.Hide();
    }

    private void LayoutBattleSidebar()
    {
        float x = BattleSidebarLeft, w = BattleSidebarWidth;
        void Place(Control control, float dx, float y, float width, float height)
        {
            control.Position = new(x + dx, y);
            control.Size = new(width, height);
        }
        Place(objective, 12, 42, w - 24, 56);
        Place(hudGoalTask, w - 104, 226, 104, 18);
        bool portrait = hudPortrait.Texture != null;
        Place(units, portrait ? 56 : 0, 110, w - (portrait ? 120 : 64), 26);
        Place(hudDetails, w - 60, 110, 60, 26);
        Place(hudPortrait, 0, 110, 48, 26);
        Place(hudModel, 0, 136, w, 54);
        Place(hudEquipment, 0, 190, w, 18);
        Place(hudResources, 0, 208, w, 18);
        Place(hudSource, 0, 226, w - 108, 18);
        Place(hudPrimary, 0, 244, routeAlternative.Visible ? w - 112 : w, 26);
        Place(hudFeedback, 0, 278, w, 36);
        Place(routeAlternative, w - 108, 244, 108, 26);
        routeAlternative.Text = routeChoice?.Point != null ? "Отмена" : "Другая точка";
        // Deep evidence stays one step away while the live report stream is visible.
        Place(deskClose, 0, 45, w, 32);
        bool summaryPage = page == Page.Guide, showingEvent = page == Page.Event;
        for (int i = 0; i < tabs.Length; i++)
            Place(tabs[i], i % 3 * (w / 3), 86 + i / 3 * 36, w / 3 - 6, 32);
        Place(panel, 0, deskExpanded ? showingEvent ? 153 : 167 : 256,
            w, deskExpanded ? summaryPage ? 236 : BattleShellSize.Y - 247 : 262);
        Place(states, 0, 167, w, 34);
        Place(scroll, 0, 209, w, BattleShellSize.Y - 269);
        Place(filter, w - 104, 401, 104, 30);
        Place(older, 0, 401, 30, 30);
        Place(newer, 36, 401, 30, 30);
        Place(latest, 72, 401, Math.Min(128, w - 184), 30);
        Place(feed, 0, 440, w, BattleShellSize.Y - 500);
        Place(recentPanel, 0, 440, w, BattleShellSize.Y - 500);
        for (int i = 0; i < rows.Length; i++)
        {
            rows[i].Open.Position = new(0, i * 54);
            rows[i].Open.Size = new(w, 54);
            rows[i].Detail.Position = new(0, 23);
            rows[i].Title.Size = rows[i].Detail.Size = new(w - 22, 23);
            rows[i].Open.GetChild<Label>(2).Position = new(w - 17, 0);
        }
        Place(eventSource, 0, 87, w, 22);
        Place(eventStamp, 0, 115, w, 30);
        Place(backToEvents, 0, BattleShellSize.Y - 50, w, 32);
        Place(newerEvent, 0, BattleShellSize.Y - 71, w, 18);
    }
}
