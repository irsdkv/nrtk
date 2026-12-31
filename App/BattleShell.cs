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
        battleSession = new MenuButton { Name = "Session", Text = "Сеанс  ▾" };
        battleSession.AddThemeFontOverride("font", AtlasUi.Bold);
        battleSession.AddThemeFontSizeOverride("font_size", 15);
        Paint(battleSession, AtlasUi.Deep, AtlasUi.White);
        AddChild(battleSession);
        var menu = battleSession.GetPopup();
        menu.AddItem("Сохранить бой · F5", 0);
        menu.AddItem("Загрузить бой · F9", 1);
        menu.AddItem("Начать сначала…", 2);
        menu.AddSeparator();
        menu.AddItem("Программы и восстановление…", 3);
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
        Paint(battleSpeed, AtlasUi.Pale, Ink);
        battleSpeed.ItemSelected += index => SelectSpeed(Array.IndexOf(SpeedOptions, battleSpeed.GetItemId((int)index)));
        AddChild(battleSpeed);
        battleFold = MakeButton("›", 1120, 8, 32, 32, ToggleBattleSidebar);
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
        battleSession.GetPopup().SetItemDisabled(battleSession.GetPopup().GetItemIndex(10), !episode.Finished);
        battleFold.Text = battleSidebarFolded ? "‹" : "›";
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
        Place(sessionState, width - 160, 2, 112, 44);
        sessionState.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        sessionState.AddThemeFontSizeOverride("font_size", 12);
        Place(battleFold, width - 40, 8, 32, 32);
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

        Place(battleFeedHost, side, 296, sideWidth, Math.Max(80, height - (battleInputExpanded ? 612 : 380)));
        float inputHeight = battleInputExpanded ? 300 : 68;
        Place(battleInputHost, battleSidebarFolded ? 8 : side, height - inputHeight - 8,
            battleSidebarFolded ? width - 16 : sideWidth, inputHeight);
        Place(battleVoiceMicHost, 8, 16, 76, 36);
        Place(battleVoiceReviewHost, 8, 68, sideWidth - 16, 232);

        LayoutBattleSidebar();
        if (!battleSidebarFolded) return;
        // Until the inline providers join, keep the ordinary working entries in
        // the folded footer. The selected machine never becomes a recipient.
        foreach (var control in new Control[] { objective, hudPortrait, hudPortraitHint, hudModel, hudEquipment,
                     hudSource, hudFeedback, hudRecipient, hudPrimary, hudGoalTask, routeAlternative,
                     panel, states, scroll, filter, older, newer, latest, feed, recentPanel, deskClose,
                     eventSource, eventStamp, backToEvents, newerEvent }.Concat(hudVitalTitles).Concat(hudVitalValues).Concat(tabs))
            control.Hide();
        units.Show();
        Place(units, 8, height - 64, Math.Max(240, width - 650), 40);
        participantMessages.Show();
        Place(participantMessages, width - 634, height - 64, 308, 40);
        deskMore.Show();
        Place(deskMore, width - 318, height - 64, 310, 40);
    }

    private void LayoutBattleSidebar()
    {
        float x = BattleSidebarLeft, w = BattleSidebarWidth;
        bool known = HudHasReading;
        void Place(Control control, float dx, float y, float width, float height)
        {
            control.Position = new(x + dx, y);
            control.Size = new(width, height);
        }
        Place(objective, 14, 68, w - 28, 104);
        Place(hudGoalTask, 84, 191, w - 84, 26);
        Place(units, known ? 92 : 0, 220, known ? w - 92 : w, 34);
        Place(hudPortrait, 0, 218, 80, 70);
        Place(hudPortraitHint, 0, 230, 80, 40);
        Place(hudModel, 92, 258, w - 92, 36);
        float cell = w / 3;
        for (int i = 0; i < 3; i++)
        {
            Place(hudVitalTitles[i], i * cell, 300, cell - 6, 20);
            Place(hudVitalValues[i], i * cell, 320, cell - 6, 24);
        }
        Place(hudEquipment, 0, 348, w, 20);
        Place(hudSource, known ? 10 : 14, known ? 374 : 282, w - (known ? 20 : 28), known ? 41 : 124);
        Place(hudFeedback, 0, 428, w, 76);
        Place(hudRecipient, 0, 506, w, 21);
        Place(routeAlternative, 0, 504, w, 23);
        Place(hudPrimary, 0, 530, w, 42);
        Place(participantMessages, 0, 580, w, 34);
        Place(deskMore, 0, 621, w, 32);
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
