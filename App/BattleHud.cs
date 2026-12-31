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
        objective.AddThemeFontSizeOverride("normal_font_size", 14);
        roles.AddThemeFontSizeOverride("font_size", 14);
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
            tab.AddThemeFontSizeOverride("font_size", 13);
            bool active = (Page)i == page;
            Paint(tab, active ? Teal : AtlasUi.Pale, active ? AtlasUi.White : Ink);
        }
        tabs[0].Text = "Ход боя";
        tabs[1].Text = "Машина";
        tabs[2].Text = "Техника";
        tabs[3].Text = "Сообщения";
        tabs[4].Text = "Метки";
        panel.Visible = deskExpanded && page != Page.List;
        nodes.Visible = instructions.Visible = false;
        LayoutHudSummary();
        states.Visible = scroll.Visible = deskExpanded && page == Page.List;
        filter.Visible = deskExpanded && summaryPage;
        older.Visible = newer.Visible = latest.Visible = feed.Visible = deskExpanded && summaryPage && detailed;
        recentPanel.Visible = deskExpanded && summaryPage && !detailed;
        eventSource.Visible = eventStamp.Visible = backToEvents.Visible = deskExpanded && showingEvent;
        UpdateNewerEvent();
        if (!showingEvent) eventSource.Text = eventStamp.Text = "";
    }

    private void DrawBattleHud()
    {
        float side = BattleSidebarLeft, width = BattleSidebarWidth;
        DrawRect(new Rect2(0, 0, BattleShellSize.X, 48), AtlasUi.White);
        DrawLine(new(0, 48), new(BattleShellSize.X, 48), Rule);
        if (battleSidebarFolded) return;
        if (!deskExpanded)
        {
            DrawRect(new Rect2(side, 56, width, 132), AtlasUi.Warm);
            DrawRect(new Rect2(side, 56, 3, 132), AtlasUi.Gold);
            Text(side, 208, "СМОТРИМ", 11, Muted, true);
            if (hudObjectiveProgress is { } progress)
            {
                DrawRect(new Rect2(side + 14, 172, width - 28, 4), new Color("d6cda9"));
                DrawRect(new Rect2(side + 14, 172, (width - 28) * progress, 4), hudObjectiveAttack ? Teal : Red);
            }
            if (HudHasReading)
            {
                DrawLine(new(side, 298), new(side + width, 298), Rule);
                DrawLine(new(side, 345), new(side + width, 345), Rule);
                DrawRect(new Rect2(side, 373, width, 43), AtlasUi.Pale);
            }
            else DrawRect(new Rect2(side, 270, width, 148), AtlasUi.Pale);
        }
        else
        {
            DrawRect(new Rect2(side - 8, 56, width + 16, BattleShellSize.Y - 64), AtlasUi.Paper);
            if (page == Page.Guide)
            {
                if (!detailed) Text(side, 441, "События", 17, Ink, true);
                if (detailed ? printed == 0 : recent.Count == 0)
                    Text(side, 482, "Событий пока нет", 14, Muted);
            }
        }
    }
}
