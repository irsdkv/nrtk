using Godot;

namespace Nrtk;

public partial class Battle
{
    private Button hudGoalTask = null!;

    private void SetupHudGoal()
    {
        hudGoalTask = MakeButton("Исходная задача  ›", 916, 271, 228, 26, ShowInitialTask);
        hudGoalTask.Name = "HudGoalTask";
        hudGoalTask.AddThemeFontSizeOverride("font_size", 13);
        hudGoalTask.ClipText = true;
        hudGoalTask.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        AtlasUi.Paint(hudGoalTask, AtlasAction.Link);
    }

    private bool OwnSupport(VehicleRow row, GoalBrief goal) => view is { } actor &&
        actor.Brief.Role is ActorRole.Operator or ActorRole.Onboard &&
        actor.Assignment?.Vehicle == row.Vehicle && goal.Vehicles.IsEmpty;

    private static string PlannedGoalRole(GoalBrief goal) => goal.Contest switch
    {
        { Kind: BattleKind.Position, Attacking: true } => "захват",
        { Kind: BattleKind.Position, Attacking: false } => "защита",
        { Kind: BattleKind.Flag, Attacking: true } => "доставка флага",
        { Kind: BattleKind.Flag, Attacking: false } => "защита флага",
        { Kind: BattleKind.Elimination, Attacking: true } => "уничтожение",
        { Kind: BattleKind.Elimination, Attacking: false } => "сохранение",
        { Kind: BattleKind.Endurance, Attacking: true } => "захват или бой",
        { Kind: BattleKind.Endurance, Attacking: false } => "оборона",
        _ => "выполнение цели"
    };

    private string GoalParticipation(VehicleRow? row, GoalBrief? goal)
    {
        if (row == null) return "Выберите машину для просмотра её роли в задаче.";
        if (goal?.Vehicles.Contains(row.Vehicle) == true)
            return $"«{row.Vehicle}» указана в доступном задании для выполнения цели: {PlannedGoalRole(goal)}.";
        if (goal != null && OwnSupport(row, goal))
            return $"По исходному заданию «{row.Vehicle}» обеспечивает поддержку. Эта машина не даёт зачёт цели.";
        string source = view == null ? "В сведениях выбранной стороны" : "В сведениях этого участника";
        return $"{source} роль машины «{row.Vehicle}» в зачёте цели не указана. Это не означает, что она не участвует.";
    }

    private void RefreshHudGoal(VehicleRow? row)
    {
        var goal = HudGoal;
        hudGoalTask.Text = row == null ? "Исходная задача  ›" : goal?.Vehicles.Contains(row.Vehicle) == true
            ? $"По задаче · {PlannedGoalRole(goal)}  ›" : goal != null && OwnSupport(row, goal)
                ? "По задаче · поддержка  ›" : "Роль не указана  ›";
        hudGoalTask.TooltipText = GoalParticipation(row, goal) +
            "\nОткрыть исходную задачу. Плановая роль не подтверждает текущее положение или исправность. Адресат указания не изменится.";
    }

    private void ShowInitialTask()
    {
        var actor = view;
        var goal = HudGoal;
        var row = roster.ElementAtOrDefault(selected);
        ShowSheet("Исходная задача");
        sheet!.Color = AtlasUi.Paper;
        var source = CaptionAt(actor == null ? "Режим исследователя · сведения о цели выбранной стороны" :
            $"Чьи сведения: участник «{actor.Actor}». Смотрим: «{row?.Vehicle ?? "машина не выбрана"}».",
            40, 91, 1080, 60, Ink, 17);
        source.TooltipText = source.Text;
        var scroll = Put(new ScrollContainer
        {
            Name = "InitialTaskScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FocusMode = FocusModeEnum.All
        }, 40, 162, 1080, 514);
        AtlasUi.StyleDetails(scroll, "Исходная задача участника");
        var text = new RichTextLabel
        {
            Name = "InitialTaskText", FitContent = true, ScrollActive = false, SelectionEnabled = true,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        text.AddThemeFontOverride("normal_font", AtlasUi.Body);
        text.AddThemeFontOverride("bold_font", AtlasUi.Bold);
        text.AddThemeFontSizeOverride("normal_font_size", 18);
        text.AddThemeColorOverride("default_color", Ink);
        text.AddThemeConstantOverride("line_separation", 5);
        StyleTextSelection(text);
        scroll.AddChild(text);
        void Heading(string heading)
        {
            text.PushFont(AtlasUi.Bold);
            text.AddText(heading + "\n");
            text.Pop();
        }
        Heading("Роль выбранной машины по заданию");
        text.AddText(GoalParticipation(row, goal) + "\n\n");
        Heading(actor == null ? "Исходные вводные" : $"Исходные вводные участника «{actor.Actor}»");
        text.AddText(actor?.Brief.InitialInfo is { Length: > 0 } info ? info + "\n\n" :
            "В этих сведениях исходные вводные не предоставлены.\n\n");
        if (goal != null)
        {
            Heading("Условие цели по заданию");
            if (goal.Contest is { } contest) text.AddText(ContestTask(contest) + "\n");
            text.AddText(GoalCondition(goal.Function) + "\n");
            text.AddText(goal.Vehicles.IsEmpty ? "В доступном списке зачётные машины не перечислены.\n" :
                "Зачётные машины в доступном списке: " + string.Join(", ", goal.Vehicles.Select(v => $"«{v}»")) + ".\n");
            if (actor?.Brief.Role is ActorRole.Operator or ActorRole.Onboard)
                text.AddText("Это личные сведения участника; список не описывает всю технику стороны.\n");
            if (goal.Function == FunctionKind.Drive)
                text.AddText("Для этой цели требуется рабочий привод; отсутствие зарядов само по себе не исключает машину из зачёта.\n");
            text.AddText("\n");
        }
        Heading("План, показания и указания — разные сведения");
        text.AddText("Исходные вводные описывают задание на начало боя. Они не подтверждают нынешнее положение, исправность или установленные детали. " +
            "Последний полученный снимок показан в карточке машины вместе с возрастом; донесения и ответы — в сообщениях и журнале. " +
            "Действующие задачи и указания доступны через «Почта и указания…».\n");
        var footer = CaptionAt(actor == null ? "Просмотр сведений. Для указаний сначала выберите участника." :
            $"Адресат указания остаётся «{actor.Actor}». Возврат к карте сохраняет паузу; продолжение боя — отдельное действие.",
            40, 692, 1080, 54, Muted, 15);
        footer.TooltipText = footer.Text;
        scroll.GrabFocus();
    }
}
