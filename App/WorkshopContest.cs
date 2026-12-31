using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private static readonly (BattleKind? Kind, string Name)[] PlanKinds =
    [
        (null, "Классический сценарий"),
        (BattleKind.Position, "Захват и удержание"),
        (BattleKind.Elimination, "Уничтожение и выживание"),
        (BattleKind.Flag, "Похищение флага"),
        (BattleKind.Endurance, "Оборона на истощение")
    ];

    private static string GoalGuide(BattleKind? kind, bool attacking, string defender) => kind switch
    {
        BattleKind.Elimination when attacking =>
            $"Уничтожьте все выбранные платформы «{TeamPresentation.Name(defender)}». Здесь выберите машины, чьи операторы и бортовые программы получат задачу.",
        BattleKind.Elimination =>
            "Выберите защищаемые машины на карте, вне резерва. Достаточно сохранить хотя бы одну платформу до конца боя. Потеря связи не означает уничтожение.",
        BattleKind.Flag =>
            (attacking ? "Задайте домашнюю зону доставки. Подберите флаг на базе обороны и вернитесь с ним домой."
                : "Задайте базу флага. Её радиус определяет дальность подбора и возврата. Не допускайте доставки на базу атаки.") +
            " Круги баз не должны касаться или пересекаться. Для действий с флагом нужна выбранная машина на земле с работающей функцией.",
        BattleKind.Position or BattleKind.Endurance =>
            (attacking ? $"Займите позицию без соперника. Центр и радиус задаёт сторона «{TeamPresentation.Name(defender)}»."
                : "Задайте общую позицию. Вход защитника прерывает захват.") +
            " Учитываются выбранные машины на земле с работающей функцией." +
            (kind != BattleKind.Endurance ? "" : $" Атака также побеждает при уничтожении всех выбранных платформ «{TeamPresentation.Name(defender)}». Они должны начинать бой вне резерва."),
        _ => "Итог каждой стороны определяется отдельно. В круге нужна хотя бы одна выбранная машина с работающей функцией. Досрочное условие проверяется при старте и на событиях модели, в том числе между решениями."
    };

    private void DescribeContest(RichTextLabel text, ContestRules rules)
    {
        var attack = scenario.Goals[0].Side == scenario.EndWhen ? scenario.Goals[0] : scenario.Goals[1];
        var defense = scenario.Goals[0] == attack ? scenario.Goals[1] : scenario.Goals[0];
        string Vehicles(Goal g)
        {
            var fleet = scenario.Vehicles.Where(v => v.Side == g.Side).Select(v => v.Vehicle).ToArray();
            var ids = g.Vehicles ?? fleet;
            return ids.Length > 3 && ids.ToHashSet().SetEquals(fleet) ? $"все машины ({ids.Length})" : string.Join(", ", ids);
        }
        static string Area(Goal g) => $"({g.Center.X}, {g.Center.Y}) м, радиус {g.RadiusM} м";
        text.PushFont(A.Bold);
        text.AddText($"{PlanKinds.First(p => p.Kind == rules.Kind).Name} · атака · {TeamPresentation.Name(attack.Side)}, оборона · {TeamPresentation.Name(defense.Side)}\n");
        text.Pop();
        if (rules.Kind == BattleKind.Elimination)
        {
            text.AddText($"Цели атаки — {Vehicles(defense)}. Для победы уничтожьте все эти платформы. " +
                "Обороне достаточно сохранить хотя бы одну до конца боя. Потеря связи не означает уничтожение.");
            return;
        }
        if (rules.Kind == BattleKind.Flag)
            text.AddText($"Заберите флаг {Area(defense)}. Доставьте на базу {Area(attack)}. " +
                "Защитник возвращает выпавший флаг касанием.\n");
        else
            text.AddText($"Захват — {rules.CaptureSeconds} с подряд в круге {Area(defense)}, без защитников." +
                (rules.Kind == BattleKind.Endurance ? " Атака также побеждает, уничтожив все выбранные платформы обороны." : "") + "\n");
        if (rules.Kind is BattleKind.Position or BattleKind.Endurance)
            text.AddText("Отсчёт сбрасывается, если подходящая машина обороны входит в круг или в нём не остаётся подходящей машины атаки.\n");
        text.AddText($"Если атака не успеет за {DurationCaption(scenario.DurationUs)}, победят {TeamPresentation.Name(defense.Side)}.\n");
        foreach (var goal in scenario.Goals)
        {
            text.PushColor(SideColor(goal.Side));
            text.AddText($"{TeamPresentation.Name(goal.Side)} · {Vehicles(goal)} · на земле, нужна функция «{GoalFunctions.ElementAtOrDefault((int)goal.Function) ?? "?"}»\n");
            text.Pop();
        }
    }

    private static readonly string[] GoalFunctions = ["Движение", "Наблюдение", "Нагрузка", "Контроллер", "Связь"];
}
