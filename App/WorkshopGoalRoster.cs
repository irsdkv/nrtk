namespace Nrtk;

public partial class Workshop
{
    private static string PreparationBuildName(Build build) =>
        build.Origin is { } origin && build.Id == origin.BuildId ? origin.Name : build.Id;

    private string PreparationController(Placement vehicle)
    {
        var controllers = scenario.Functions.Where(f => f.Vehicle == vehicle.Vehicle && f.Actor != null)
            .Select(f => f.Actor).Distinct().ToArray();
        return controllers.Length == 1 ? $"Управляет · {controllers[0]}" : InitialDuties(vehicle).Summary;
    }

    private string PreparationGoalRosterTitle(Goal goal) => scenario.Contest?.Kind switch
    {
        BattleKind.Position => goal.Side == scenario.EndWhen ? "Машины для захвата" : "Машины для срыва захвата",
        BattleKind.Endurance => goal.Side == scenario.EndWhen ? "Машины для захвата" : "Защищаемые машины",
        BattleKind.Flag => goal.Side == scenario.EndWhen ? "Машины для доставки флага" : "Машины для возврата флага",
        BattleKind.Elimination => goal.Side == scenario.EndWhen ? "Получатели задачи" : "Защищаемые платформы",
        _ => "Машины для цели"
    };

    private string PreparationGoalRosterHint(Goal goal)
    {
        bool attack = goal.Side == scenario.EndWhen;
        string purpose = scenario.Contest?.Kind switch
        {
            BattleKind.Position => attack
                ? "Только эти машины начинают и поддерживают захват круга. Остальной отряд помогает им."
                : "Только эти машины прерывают захват своим присутствием в круге. Остальной отряд помогает им.",
            BattleKind.Endurance => attack
                ? "Эти машины могут захватить круг. Для победы через уничтожение обороны действовать может весь отряд."
                : "Это защищаемые цели. Они также прерывают захват своим присутствием в круге.",
            BattleKind.Flag => attack
                ? "Только эти машины могут подобрать флаг и доставить его домой. Остальной отряд помогает им."
                : "Только эти машины могут вернуть выпавший флаг и помешать подбору в круге. Остальной отряд помогает им.",
            BattleKind.Elimination => attack
                ? "Операторы этих машин получают задачу уничтожения. Действовать может весь отряд. Цели обороны перечислены в правилах."
                : "Для победы достаточно сохранить хотя бы одну из этих платформ. Остальной отряд защищает их.",
            _ => "Для зачёта цели нужна одна из этих машин в заданной зоне с работающей функцией."
        };
        if (scenario.Contest?.Kind is BattleKind.Position or BattleKind.Endurance or BattleKind.Flag)
        {
            string condition = goal.Function switch
            {
                FunctionKind.Drive => "рабочим приводом", FunctionKind.Payload => "исправным орудием с зарядом",
                FunctionKind.Camera => "работающим датчиком наблюдения", FunctionKind.Radio => "работающей радиостанцией",
                FunctionKind.Controller => "работающим контроллером", _ => "работающим устройством"
            };
            purpose += $" Для действий с целью машина должна быть на земле с {condition}.";
        }
        return purpose + " Список взят из текущего плана, готовность на старте оценена предварительно.";
    }

    private string PreparationGoalRole(Placement vehicle)
    {
        var goal = scenario.Goals.FirstOrDefault(g => g.Side == vehicle.Side);
        if (goal == null) return "";
        if (goal.Vehicles?.Contains(vehicle.Vehicle) == false) return "Поддержка";
        bool attack = goal.Side == scenario.EndWhen;
        return scenario.Contest?.Kind switch
        {
            BattleKind.Position => attack ? "Захват" : "Срыв захвата",
            BattleKind.Endurance => attack ? "Захват" : "Цель обороны",
            BattleKind.Flag => attack ? "Доставка флага" : "Возврат флага",
            BattleKind.Elimination => attack ? "Задача атаки" : "Цель обороны",
            _ => "Для цели"
        };
    }
}
