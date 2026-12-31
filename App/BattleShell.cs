using Godot;

namespace Nrtk;

public partial class Battle
{
    private MenuButton battleSession = null!;
    private OptionButton battleSpeed = null!;
    private Label battleClock = null!, battleViewLabel = null!;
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
                case 4: ShowReserve(); break;
                case 5: Navigate(AtlasPage.Home); break;
                case 6: Navigate(AtlasPage.Setup); break;
                case 7: Navigate(AtlasPage.Catalog); break;
                case 8: Navigate(AtlasPage.Constructor); break;
                case 9: Navigate(AtlasPage.Modes); break;
                case 10 when episode.Finished: ShowResults(); break;
            }
        };
        battleClock = AtlasUi.Place(this, AtlasUi.Text("", 14, Ink, true), 98, 2, 160, 44);
        battleClock.Name = "BattleClock";
        battleClock.ClipText = true;
        battleViewLabel = AtlasUi.Place(this, AtlasUi.Text("ЧЬИ СВЕДЕНИЯ", 10, Muted, true), 490, 0, 240, 16);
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
        menu.SetItemDisabled(personal, view == null || battleInputReviewActive);
        menu.SetItemTooltip(personal, battleInputReviewActive ? "Завершите запись и проверку голоса." :
            "Постоянная инструкция и задачи участника, чьи сведения открыты. Нижний черновик сохраняется.");
        battleFold.Text = battleSidebarFolded ? "Панель" : "Карта";
        battleFold.TooltipText = battleSidebarFolded ? "Показать панель боя · Esc" : "Больше карты · свернуть панель боя";
        LayoutBattleShell();
    }

    private void RefreshBattleClock()
    {
        if (battleClock == null) return;
        string state = episode.Finished ? "Бой завершён" : NeedsProgram || episode.Cycle.TechnicalPause ? "Техническая пауза" :
            episode.Paused ? "На паузе" : episode.Cycle.Waiting ? "Ждём решения" : "Идёт бой";
        battleClock.Text = $"{HudClock(episode.NowUs)} / {HudClock(BattleDurationUs)}\n{state}";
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
        Place(battleSession, 8, 8, 82, 32);
        Place(battleClock, 98, 2, 160, 44);
        Place(play, 266, 8, 112, 32);
        play.ClipText = true;
        Place(battleSpeed, 386, 8, 96, 32);
        float viewWidth = width - 920;
        Place(battleViewLabel, 490, 0, viewWidth, 16);
        Place(roles, 490, 16, viewWidth, 28);
        Place(voiceCommands, width - 422, 8, 116, 32);
        voiceCommands.Visible = true; // F4 already works in every permitted viewpoint.
        Place(sideOverview, width - 298, 8, 130, 32);
        Place(results, width - 298, 8, 130, 32);
        results.Visible = episode.Finished;
        sideOverview.Visible = !episode.Finished && episode.PlayerSide == null;
        Place(sessionState, width - 160, 2, 72, 44);
        sessionState.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        sessionState.AddThemeFontSizeOverride("font_size", 12);
        Place(battleFold, width - 80, 8, 72, 32);
        restartBattle.Hide();
        saveBattle.Hide();
        loadBattle.Hide();
        saveStatus?.Hide();

        float bottom = battleSidebarFolded ? 112 : 48;
        var map = new Rect2(8, 56, battleSidebarFolded ? width - 16 : side - 16, height - 64 - bottom);
        if (mapFrame.Position != map.Position || mapCanvas.Size != map.Size) SetMapRect(map);
        Place(teamStrip, 8, height - bottom, map.Size.X - 120, 40);
        Place(allMachines, map.End.X - 112, height - bottom, 112, 40);
        foreach (var button in teamButtons) button.CustomMinimumSize = new(132, 36);
        Place(notice, map.Position.X + 12, map.End.Y - 80, map.Size.X - 24, 64);

        Place(battleFeedHost, side, 336, sideWidth, Math.Max(108, height - (battleInputExpanded ? 652 : 420)));
        battleFeedHost.Visible = !deskExpanded && !battleSidebarFolded;
        float inputHeight = battleInputExpanded ? 300 : 68;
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
        Place(objective, 12, 60, w - 24, 56);
        Place(hudGoalTask, w - 104, 244, 104, 18);
        bool portrait = hudPortrait.Texture != null;
        Place(units, portrait ? 56 : 0, 128, w - (portrait ? 120 : 64), 26);
        Place(hudDetails, w - 60, 128, 60, 26);
        Place(hudPortrait, 0, 128, 48, 26);
        Place(hudModel, 0, 154, w, 54);
        Place(hudEquipment, 0, 208, w, 18);
        Place(hudResources, 0, 226, w, 18);
        Place(hudSource, 0, 244, w - 108, 18);
        Place(hudPrimary, 0, 262, routeAlternative.Visible ? w - 112 : w, 26);
        Place(hudFeedback, 0, 296, w, 36);
        Place(routeAlternative, w - 108, 262, 108, 26);
        routeAlternative.Text = routeChoice?.Point != null ? "Отмена" : "Другая точка";
        // Deep evidence stays one step away while the live report stream is visible.
        Place(deskClose, 0, 63, w, 32);
        bool summaryPage = page == Page.Guide, showingEvent = page == Page.Event;
        for (int i = 0; i < tabs.Length; i++)
            Place(tabs[i], i % 3 * (w / 3), 104 + i / 3 * 36, w / 3 - 6, 32);
        Place(panel, 0, deskExpanded ? showingEvent ? 171 : 185 : 274,
            w, deskExpanded ? summaryPage ? 218 : BattleShellSize.Y - 265 : 244);
        Place(states, 0, 185, w, 34);
        Place(scroll, 0, 227, w, BattleShellSize.Y - 287);
        Place(filter, w - 104, 419, 104, 30);
        Place(older, 0, 419, 30, 30);
        Place(newer, 36, 419, 30, 30);
        Place(latest, 72, 419, Math.Min(128, w - 184), 30);
        Place(feed, 0, 458, w, BattleShellSize.Y - 518);
        Place(recentPanel, 0, 458, w, BattleShellSize.Y - 518);
        for (int i = 0; i < rows.Length; i++)
        {
            rows[i].Open.Position = new(0, i * 54);
            rows[i].Open.Size = new(w, 54);
            rows[i].Detail.Position = new(0, 23);
            rows[i].Title.Size = rows[i].Detail.Size = new(w - 22, 23);
            rows[i].Open.GetChild<Label>(2).Position = new(w - 17, 0);
        }
        Place(eventSource, 0, 105, w, 22);
        Place(eventStamp, 0, 133, w, 30);
        Place(backToEvents, 0, BattleShellSize.Y - 50, w, 32);
        Place(newerEvent, 0, BattleShellSize.Y - 71, w, 18);
    }
}
