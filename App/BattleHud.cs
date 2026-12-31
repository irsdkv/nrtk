using Godot;

namespace Nrtk;

public partial class Battle
{
    private bool deskExpanded;
    private Button deskMore = null!, deskClose = null!, participantMessages = null!, allMachines = null!;
    private ScrollContainer teamStrip = null!;
    private HBoxContainer teamCards = null!;
    private readonly List<Button> teamButtons = [];

    private void SetupBattleHud()
    {
        SetMapRect(new(16, 135, 800, 530));
        play.Position = new(220, 83);
        play.Size = new(142, 42);
        restartBattle.Position = new(541, 83);
        restartBattle.Size = new(86, 42);
        saveBattle.Position = new(638, 83);
        saveBattle.Size = new(100, 42);
        loadBattle.Position = new(748, 83);
        loadBattle.Size = new(100, 42);
        results.Position = new(858, 83);
        results.Size = new(110, 42);
        roles.Position = new(984, 94);
        roles.Size = new(160, 31);
        roles.AddThemeFontSizeOverride("font_size", 14);
        objective.Position = new(846, 148);
        objective.Size = new(284, 114);
        objective.AddThemeFontSizeOverride("normal_font_size", 14);
        units.Position = new(924, 300);
        units.Size = new(220, 34);
        notice.Position = new(32, 574);
        notice.Size = new(760, 64);
        sessionState.Position = new(832, 734);
        sessionState.Size = new(312, 23);
        sessionState.AddThemeFontSizeOverride("font_size", 12);

        deskMore = MakeButton("Сведения и журнал  ›", 832, 701, 312, 32, () =>
        {
            deskExpanded = true;
            ShowPage(Page.Guide);
        });
        deskMore.Name = "DeskMore";
        Paint(deskMore, AtlasUi.Pale, Ink);
        participantMessages = MakeButton("Почта и указания…", 832, 660, 312, 34, OpenGeneralCommunication);
        participantMessages.Name = "ParticipantMessages";
        participantMessages.TooltipText = "Почта внутри игры и обычные указания игрока. Полученные сообщения — в сведениях и журнале.";
        Paint(participantMessages, AtlasUi.White, Ink);
        deskClose = MakeButton("К машине  ‹", 832, 143, 312, 32, CloseDesk);
        deskClose.Name = "CloseDesk";
        Paint(deskClose, AtlasUi.Deep, AtlasUi.White);
        deskClose.TooltipText = "Вернуться к краткой сводке · Esc";

        teamStrip = AtlasUi.Place(this, new ScrollContainer
        {
            Name = "TeamStrip", HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true
        }, 16, 673, 680, 58);
        teamCards = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        teamCards.AddThemeConstantOverride("separation", 6);
        teamStrip.AddChild(teamCards);
        allMachines = MakeButton("Вся техника  ›", 704, 673, 112, 56, () => ShowPage(Page.List));
        allMachines.Name = "AllMachines";
        allMachines.AddThemeFontSizeOverride("font_size", 13);
        allMachines.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        Paint(allMachines, AtlasUi.Deep, AtlasUi.White);
        BuildTeamStrip();
        SetupHudSummary();
    }

    private void CloseDesk()
    {
        deskExpanded = false;
        ShowPage(Page.Guide);
        deskMore.GrabFocus();
    }

    private void BuildTeamStrip()
    {
        if (teamCards == null) return;
        foreach (var child in teamCards.GetChildren()) child.Free();
        teamButtons.Clear();
        for (int i = 0; i < roster.Length; i++)
        {
            int index = i;
            var button = new Button
            {
                Name = $"TeamMachine{i}", Alignment = HorizontalAlignment.Left,
                CustomMinimumSize = new(132, 52), ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                SizeFlagsVertical = SizeFlags.ExpandFill
            };
            button.AddThemeFontOverride("font", AtlasUi.Body);
            button.AddThemeFontSizeOverride("font_size", 13);
            button.Pressed += () => Select(index);
            teamCards.AddChild(button);
            teamButtons.Add(button);
        }
        RefreshTeamStrip();
    }

    private void RefreshTeamStrip()
    {
        if (teamCards == null) return;
        for (int i = 0; i < teamButtons.Count; i++)
        {
            var row = roster[i];
            var stored = view?.Stock.Balances.FirstOrDefault(b => b.Item.Kind == StockKind.Equipment &&
                b.Item.Id == row.Vehicle && b.Stored > 0 && b.ObservedUs >= (row.Sample?.SampleUs ?? 0));
            bool old = row.Sample is { } reading && Stale(reading.SampleUs);
            int charges = row.World?.Charges ?? row.Sample?.Charges ?? 0;
            string state = stored != null ? "Резерв · по учёту" : !row.Access ? "Нет новых данных" :
                row.Known && row.HasPayload == true && charges == 0 ? old ? "Было 0 зарядов" : "Нет зарядов" :
                row.Known && row.HasPayload == true && row.Payload == false ? old ? "Было не готово" : "Орудие не готово" :
                old ? $"Архив · {HudAge(row.Sample!.SampleUs)}" : row.Known ? MovementSummary(row) : "Ждём донесение";
            teamButtons[i].Text = episode.NowUs == 0 && !row.Known && stored == null
                ? row.Vehicle : $"{row.Vehicle}\n{state}";
            teamButtons[i].TooltipText = $"{row.Vehicle} · {TeamPresentation.Name(row.Side)}\n{state}\nВыбрать для просмотра · ← / →";
            if (old) teamButtons[i].TooltipText += $"\nПоследний снимок · {HudAge(row.Sample!.SampleUs)} назад. Текущее состояние неизвестно.";
            Paint(teamButtons[i], i == selected ? AtlasUi.Sage : AtlasUi.White, Ink);
        }
        allMachines.Text = $"Вся техника\n{roster.Length}  ›";
        allMachines.TooltipText = "Техника, доступная для просмотра. Включает резерв и машины без полученных снимков; это не число машин на поле.";
    }

    private void LayoutBattleDesk()
    {
        if (deskMore == null) return;
        objective.Visible = units.Visible = !deskExpanded;
        deskClose.Visible = deskExpanded;
        deskMore.Visible = participantMessages.Visible = !deskExpanded;
        bool summaryPage = page == Page.Guide;
        bool showingEvent = page == Page.Event;
        for (int i = 0; i < tabs.Length; i++)
        {
            var tab = tabs[i];
            tab.Visible = deskExpanded && !showingEvent;
            tab.Position = new(832 + i % 3 * 106, 184 + i / 3 * 36);
            tab.Size = new(100, 32);
            tab.AddThemeFontSizeOverride("font_size", 13);
            bool active = (Page)i == page;
            Paint(tab, active ? Teal : AtlasUi.Pale, active ? AtlasUi.White : Ink);
        }
        tabs[0].Text = "Ход боя";
        tabs[1].Text = "Машина";
        tabs[2].Text = "Техника";
        tabs[3].Text = "Сообщения";
        tabs[4].Text = "Метки";
        panel.Position = new(832, deskExpanded ? showingEvent ? 251 : 265 : 354);
        panel.Size = new(312, deskExpanded ? summaryPage ? 218 : 435 : 244);
        panel.Visible = deskExpanded && page != Page.List;
        nodes.Position = instructions.Position = new(832, 610);
        nodes.Size = instructions.Size = new(312, 42);
        nodes.Visible = instructions.Visible = false;
        LayoutHudSummary();
        states.Visible = scroll.Visible = deskExpanded && page == Page.List;
        states.Position = new(832, 265);
        states.Size = new(312, 34);
        scroll.Position = new(832, 307);
        scroll.Size = new(312, 393);
        filter.Visible = deskExpanded && summaryPage;
        filter.Position = new(1040, 499);
        filter.Size = new(104, 30);
        older.Visible = newer.Visible = latest.Visible = feed.Visible = deskExpanded && summaryPage && detailed;
        older.Position = new(832, 499);
        newer.Position = new(868, 499);
        latest.Position = new(904, 499);
        latest.Size = new(128, 30);
        older.Size = newer.Size = new(30, 30);
        feed.Position = recentPanel.Position = new(832, 538);
        feed.Size = recentPanel.Size = new(312, 162);
        recentPanel.Visible = deskExpanded && summaryPage && !detailed;
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            row.Open.Position = new(0, i * 54);
            row.Open.Size = new(312, 54);
            row.Title.Size = row.Detail.Size = new(290, 23);
            row.Detail.Position = new(0, 23);
            row.Open.GetChild<Label>(2).Position = new(295, 0);
        }
        eventSource.Visible = eventStamp.Visible = backToEvents.Visible = deskExpanded && showingEvent;
        eventSource.Position = new(832, 185);
        eventSource.Size = new(312, 22);
        eventStamp.Position = new(832, 213);
        eventStamp.Size = new(312, 30);
        backToEvents.Position = new(832, 710);
        backToEvents.Size = new(312, 32);
        newerEvent.Position = new(832, 689);
        newerEvent.Size = new(312, 18);
        UpdateNewerEvent();
        if (!showingEvent) eventSource.Text = eventStamp.Text = "";
    }

    private void DrawBattleHud()
    {
        string status = episode.Finished ? "Бой завершён" : NeedsProgram || episode.Cycle.TechnicalPause ? "Тех. пауза" :
            episode.Paused ? "На паузе" : episode.Cycle.Waiting ? "Ждём решения" : "Идёт бой";
        DrawString(AtlasUi.Display, new(16, 105), status, fontSize: 23, modulate: Ink);
        string clock = $"{HudClock(episode.NowUs)} / {HudClock(BattleDurationUs)}";
        Text(16, 122, clock, 13, Muted);
        DrawRect(new Rect2(16, 129, 190, 3), AtlasUi.Pale);
        DrawRect(new Rect2(16, 129, 190f * episode.NowUs / BattleDurationUs, 3), AtlasUi.Gold);
        Text(984, 86, "ЧЬИ СВЕДЕНИЯ", 11, Muted, true);
        if (!deskExpanded)
        {
            DrawRect(new Rect2(832, 135, 312, 132), AtlasUi.Warm);
            DrawRect(new Rect2(832, 135, 3, 132), AtlasUi.Gold);
            Text(832, 288, "МАШИНА", 12, Muted, true);
            if (hudObjectiveProgress is { } progress)
            {
                DrawRect(new Rect2(846, 251, 284, 4), new Color("d6cda9"));
                DrawRect(new Rect2(846, 251, 284 * progress, 4), hudObjectiveAttack ? Teal : Red);
            }
            if (HudHasReading)
            {
                DrawLine(new(832, 378), new(1144, 378), Rule);
                DrawLine(new(832, 425), new(1144, 425), Rule);
                DrawRect(new Rect2(832, 453, 312, 43), AtlasUi.Pale);
            }
            else DrawRect(new Rect2(832, 350, 312, 148), AtlasUi.Pale);
        }
        else
        {
            DrawRect(new Rect2(824, 135, 328, 594), AtlasUi.Paper);
            if (page == Page.Guide)
            {
                if (!detailed) Text(832, 521, "События", 17, Ink, true);
                if (detailed ? printed == 0 : recent.Count == 0)
                    Text(832, 562, "Событий пока нет", 14, Muted);
            }
        }
        DrawLine(new(832, 730), new(1144, 730), Rule);
    }
}
