namespace Nrtk;

public partial class Battle
{
    private void BattleProgress(GoalBrief goal)
    {
        var (title, detail) = HudObjectiveText(goal);
        Line(title, Teal, true);
        Line(detail);

        var row = roster.ElementAtOrDefault(selected);
        bool capture = goal.Contest!.Kind is BattleKind.Position or BattleKind.Endurance;
        if (!episode.Finished && capture && goal.Function == FunctionKind.Drive &&
            row is { HasPayload: true, Known: true } && goal.Vehicles.Contains(row.Vehicle) &&
            (row.World?.Charges ?? row.Sample?.Charges) == 0)
            Line("Захвату и его срыву не нужны заряды. Нужны привод и опора на суше.", Muted);

        if (episode.Finished)
            Line("Откройте «К итогам»: там результат и разбор полученных сведений.", Teal);
        else if (view == null)
            Line("Для указания выберите участника в «Чьи сведения».", Teal);
        else if (CanHudRoute(row))
            Line("Следующую точку можно выбрать на карте через «К машине».", Teal);
        else
            Line($"Указание получит «{view.Actor}». Через «К машине» доступны почта и указания.", Teal);

        if (!episode.Finished && capture)
            Line("Сброс означает нарушение условий; судья не сообщает, какое именно.", Muted);

        Line("\nПолученные показания и указания", Ink, true);
    }
}
