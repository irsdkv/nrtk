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
        { Kind: BattleKind.Elimination, Attacking: true } => "задача атаки",
        { Kind: BattleKind.Elimination, Attacking: false } => "цель обороны",
        { Kind: BattleKind.Endurance, Attacking: true } => "захват",
        { Kind: BattleKind.Endurance, Attacking: false } => "цель обороны",
        _ => "выполнение цели"
    };

    private string GoalParticipation(VehicleRow? row, GoalBrief? goal)
    {
        if (row == null) return "Выберите машину для просмотра её роли в задаче.";
        if (goal?.Contest?.ParticipationRule is { } actualRule)
            return actualRule;
        if (goal?.Contest is { Kind: BattleKind.Elimination, Attacking: true })
            return (goal.Vehicles.Contains(row.Vehicle) ? $"«{row.Vehicle}» указана как получатель задачи атаки. " :
                $"В доступном списке получателей задачи атаки «{row.Vehicle}» не указана. ") +
                "Уничтожение защищаемых целей учитывается независимо от того, какая машина атаки его выполнила.";
        if (goal?.Vehicles.Contains(row.Vehicle) == true)
            return $"«{row.Vehicle}» указана в доступном задании: {PlannedGoalRole(goal)}.";
        if (goal != null && OwnSupport(row, goal))
            return $"По исходному заданию «{row.Vehicle}» обеспечивает поддержку. " + (goal.Contest switch
            {
                { Kind: BattleKind.Endurance, Attacking: true } => "Она не захватывает круг, но её действия могут помочь уничтожению целей обороны.",
                { Kind: BattleKind.Endurance or BattleKind.Elimination, Attacking: false } => "Она не входит в список защищаемых целей и может прикрывать их.",
                { Kind: BattleKind.Flag, Attacking: true } => "Она не назначена для доставки флага.",
                { Kind: BattleKind.Flag, Attacking: false } => "Она не назначена для возврата флага.",
                _ => "Она не входит в группу машин для выполнения цели."
            });
        string source = view == null ? "В сведениях выбранной стороны" : "В сведениях этого участника";
        return $"{source} роль машины «{row.Vehicle}» в зачёте цели не указана. Это не означает, что она не участвует.";
    }

    private void RefreshHudGoal(VehicleRow? row)
    {
        var goal = HudGoal;
        hudGoalTask.Text = goal?.Contest?.ParticipationRule != null ? "Правило участия  ›" : row == null ? "Исходная задача  ›" : goal?.Vehicles.Contains(row.Vehicle) == true
            ? $"По задаче · {PlannedGoalRole(goal)}  ›" : goal?.Contest is { Kind: BattleKind.Elimination, Attacking: true }
                ? "Общая цель · уничтожение  ›" : goal != null && OwnSupport(row, goal)
                ? "По задаче · поддержка  ›" : "Роль не указана  ›";
        hudGoalTask.TooltipText = GoalParticipation(row, goal) +
            (goal?.Contest?.ParticipationRule != null
                ? "\nОткрыть правило судейства и доступные вводные. Последний замер не подтверждает нынешнюю исправность."
                : "\nОткрыть исходную задачу. Плановая роль не подтверждает текущее положение или исправность. Адресат указания не изменится.");
    }

    private static string MissionRosterTitle(GoalBrief goal) => goal.Contest switch
    {
        { Kind: BattleKind.Elimination, Attacking: true } => "Получатели задачи атаки",
        { Kind: BattleKind.Elimination or BattleKind.Endurance, Attacking: false } => "Защищаемые платформы",
        { Kind: BattleKind.Flag, Attacking: true } => "Машины для доставки флага",
        { Kind: BattleKind.Flag, Attacking: false } => "Машины для возврата флага",
        { Kind: BattleKind.Position or BattleKind.Endurance, Attacking: true } => "Машины для захвата",
        { Kind: BattleKind.Position, Attacking: false } => "Машины для срыва захвата",
        _ => "Машины для цели"
    };

    private static string MissionRule(GoalBrief goal)
    {
        if (goal.Contest?.ParticipationRule is { } actualRule) return actualRule;
        if (goal.Contest is { Kind: BattleKind.Elimination })
            return "Атака побеждает при уничтожении всех защищаемых платформ обороны. Учитываются действия всего отряда атаки. " +
                "Обороне достаточно сохранить одну из защищаемых платформ до конца боя. Отказ привода или камеры не означает уничтожение.";
        string rule = GoalCondition(goal.Function);
        if (goal.Contest is { Kind: BattleKind.Position or BattleKind.Endurance })
            rule += " Учитываются назначенные машины на земле. Отсчёт сбрасывается, если в круге нет подходящей машины захвата " +
                "или присутствует подходящая машина защиты. Сигнал судьи не сообщает, какое условие нарушено и кто находится в круге.";
        if (goal.Contest is { Kind: BattleKind.Endurance })
            rule += " Для победы атака может также уничтожить все защищаемые платформы; здесь учитываются действия всего отряда. " +
                "Обороне нужно сохранить хотя бы одну защищаемую платформу и не допустить захвата.";
        if (goal.Function == FunctionKind.Drive)
            rule += goal.Contest?.Kind switch
            {
                BattleKind.Position or BattleKind.Endurance => " Заряды орудия для захвата и срыва захвата не требуются.",
                BattleKind.Flag => " Заряды орудия для действий с флагом не требуются.",
                _ => " Заряды орудия для этого условия по приводу не требуются."
            };
        return rule;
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
        Heading(goal?.Contest?.ParticipationRule != null ? "Условия участия в цели" : "Роль выбранной машины по заданию");
        text.AddText(GoalParticipation(row, goal) + "\n\n");
        Heading(actor == null ? "Исходные вводные" : $"Исходные вводные участника «{actor.Actor}»");
        text.AddText(actor?.Brief.InitialInfo is { Length: > 0 } info ? info + "\n\n" :
            "В этих сведениях исходные вводные не предоставлены.\n\n");
        if (goal != null)
        {
            Heading("Условие цели по заданию");
            if (goal.Contest is { } contest) text.AddText(ContestTask(contest) + "\n");
            text.AddText(MissionRule(goal) + "\n\n");
            if (goal.Contest?.ParticipationRule == null)
            {
                Heading(MissionRosterTitle(goal) + " · доступный список");
                text.AddText(goal.Vehicles.IsEmpty ? "В этих сведениях список пуст.\n" :
                    string.Join(", ", goal.Vehicles.Select(v => $"«{v}»")) + ".\n");
            }
            if (actor?.Brief.Role is ActorRole.Operator or ActorRole.Onboard)
                text.AddText("Это личные сведения участника; список не описывает всю технику стороны.\n");
            if (row?.HasPayload == true && (row.World?.Charges ?? row.Sample?.Charges) == 0)
                text.AddText("Боезапас орудий в ходе боя не пополняется. Зарядка батареи и ремонт его не восстанавливают.\n");
            text.AddText("\n");
        }
        Heading("План, показания и указания — разные сведения");
        text.AddText("Исходные вводные описывают задание на начало боя. Они не подтверждают нынешнее положение, исправность или установленные детали. " +
            "Последний полученный снимок показан в карточке машины вместе с возрастом; донесения и ответы — в сообщениях и журнале. " +
            "Указание — в нижней панели; текущие вводные — «Получатели, текущее указание и задачи…».\n");
        var footer = CaptionAt(actor == null ? "Просмотр сведений. Для указаний сначала выберите участника." :
            $"Просмотр исходной задачи «{actor.Actor}». Адресат в нижней панели не меняется. Продолжение боя — отдельно.",
            40, 692, 1080, 54, Muted, 15);
        footer.TooltipText = footer.Text;
        scroll.GrabFocus();
    }
}
