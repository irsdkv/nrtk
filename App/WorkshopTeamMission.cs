using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private static string MatchForce(Scenario plan)
    {
        var sides = plan.Goals.Select(g => MatchRoster.Read(plan, g.Side)).ToArray();
        string deployed = $"{sides[0].Deployed} на {sides[1].Deployed} на старте";
        return sides.All(s => s.Reserve == 0) ? deployed : deployed + $" · резерв {sides[0].Reserve} + {sides[1].Reserve}";
    }

    private void PrepareMission(string name, Scenario plan)
    {
        Go(AtlasPage.Setup);
        if (!setup.Visible || !FieldsReady()) return;
        LoadPlan(new(name, plan));
    }

    private void ShowTeamMission(string name, Scenario plan)
    {
        bool hideFocus = GetViewport().GuiGetFocusOwner()?.HasFocus(true) == false;
        var rules = plan.Contest!;
        var terrain = new Terrain(plan.Map);
        var attack = plan.Goals.Single(g => g.Side == plan.EndWhen);
        var defense = plan.Goals.Single(g => g.Side != plan.EndWhen);
        bool? attacking = plan.PlayerSide == null ? null : plan.PlayerSide == attack.Side;
        string red = TeamPresentation.Name(attack.Side), blue = TeamPresentation.Name(defense.Side);
        ModePage(name, $"Исходный план · {terrain.Name} · {terrain.Width} × {terrain.Height} м · до {ModeTime(plan)}",
            () => ShowModes(rules.Kind));
        A.Place(modes, Battle.MissionMap(plan, MatchCatalog, 522), 24, 152, 522, 522);
        const int x = 586, w = 550;

        foreach (var (side, label, index) in new (string? Side, string Label, int Index)[]
        {
            (attack.Side, red + " · атака", 0), (defense.Side, blue + " · оборона", 1),
            (null, "Исследователь", 2)
        })
        {
            bool active = plan.PlayerSide == side;
            var role = A.Place(modes, A.ActionButton((active ? "✓ " : "") + label,
                () => ShowTeamMission(name, plan with { PlayerSide = side }),
                active ? AtlasAction.Selected : AtlasAction.Choice), x + index * 186, 152, 178, 44);
            role.Name = index == 0 ? "Attack" : index == 1 ? "Defense" : "Research";
            role.AddThemeFontSizeOverride("font_size", 14);
            if (active) FocusChoice(role, hideFocus);
        }

        string heading = rules.Kind switch
        {
            BattleKind.Flag => attacking switch
            {
                true => "Верните флаг на свою базу", false => "Не дайте увезти флаг", _ => "Флаг и обратный путь"
            },
            BattleKind.Position => attacking switch
            {
                true => "Возьмите под контроль переправу", false => "Срывайте захват переправы", _ => "Контроль переправы"
            },
            _ => attacking switch
            {
                true => "Уничтожьте защищаемые платформы", false => "Сохраните хотя бы одну платформу", _ => "Охота и выживание"
            }
        };
        ModeText(modes, heading, x, 213, w, 43, 27);
        string goal = rules.Kind switch
        {
            BattleKind.Flag => $"{red} должны забрать флаг и привезти его на свою базу. " +
                $"Охрана {TeamPresentation.Genitive(defense.Side)} мешает подбору рядом с собой и возвращает выпавший флаг касанием.",
            BattleKind.Position => $"Для победы {red} должны удерживать круг {rules.CaptureSeconds} с подряд без защитников из списка. " +
                "Въезд защитника или выход атакующих обнуляет отсчёт. Нужна машина на земле с рабочим приводом.",
            _ => $"{red} побеждают при уничтожении всех защищаемых платформ {TeamPresentation.Genitive(defense.Side)}. " +
                "Отказ привода, потеря камеры или связи сами по себе не означают уничтожение. Зоны захвата нет."
        };
        ModeText(modes, goal, x, 267, w, 106, 17).VerticalAlignment = VerticalAlignment.Top;

        string[] Participants(string side) => MatchRoster.Read(plan, side).Scoring;
        string Names(string[] names) => names.Length == 0 ? "список пуст" : string.Join(", ", names.Select(n =>
            $"«{n}»" + (MatchRoster.Stored(plan, plan.Vehicles.Single(v => v.Vehicle == n)) ? " (резерв)" : "")));
        string eligibility = rules.Kind == BattleKind.Elimination
            ? "Защищаемые платформы · " + Names(Participants(defense.Side)) +
                "\nОгонь прикрытия по этим целям тоже учитывается."
            : plan.PlayerSide == null
                ? $"{red} · {Names(Participants(attack.Side))}\n{blue} · {Names(Participants(defense.Side))}"
                : (rules.Kind == BattleKind.Flag ? attacking == true ? "Перевозят флаг · " : "Охраняют и возвращают флаг · "
                    : attacking == true ? "Захватывают позицию · " : "Прерывают захват · ") + Names(Participants(plan.PlayerSide));
        ModeText(modes, eligibility, x, 383, w, 70, 15, true).VerticalAlignment = VerticalAlignment.Top;
        ModeText(modes, MatchForce(plan), x, 456, w, 26, 14, true, A.Muted);
        string decision = rules.Kind switch
        {
            BattleKind.Flag when attacking == false => "Оставить охрану у флага или перехватить возвращение у моста? " +
                "Если выпавший флаг за рекой, задайте охране путь через мост: прямой маршрут через воду не пройдёт.",
            BattleKind.Flag => "Две переправы — два пути туда и обратно. Выберите подход и прикрытие перевозчика. " +
                "Если флаг потерян за рекой, задайте путь через мост: прямой маршрут через воду не пройдёт.",
            BattleKind.Position when attacking == false => "Держать охрану из списка в круге или встретить подход раньше? " +
                "Остальные машины прикрывают её, но сами захват не прерывают. Северный мост короче южного обхода.",
            BattleKind.Position => "Северный мост даёт короткий подход, южная переправа — длинный обход. " +
                "Решите, кого направить для захвата и кем прикрыть подход. Сборка меняет скорость и запас огня.",
            _ when attacking == false => "Развести защищаемые машины по разным улицам или усилить один маршрут эскортом? " +
                "После полученного предупреждения можно сменить путь, сохранив прикрытие и связь.",
            _ => "Выберите подход охотников и перекрёсток для перехвата. В бою ищите противника через наблюдателей и доклады: " +
                "исходный план не сообщает, где он находится сейчас."
        };
        ModeText(modes, decision, x, 493, w, 88, 15).VerticalAlignment = VerticalAlignment.Top;
        A.Place(modes, new ColorRect { Color = A.Warm }, x, 591, w, 77);
        A.Place(modes, new ColorRect { Color = A.Gold }, x, 591, 3, 77);
        ModeText(modes, $"Атака не успела за {ModeTime(plan)} — победа {TeamPresentation.Genitive(defense.Side)}.",
            x + 16, 596, w - 32, 28, 16, true);
        ModeText(modes, plan.PlayerSide == null ? "Исследователь видит обе стороны и может изучать решения участников."
            : "В бою — сведения выбранного участника. Доклады приходят отдельно.",
            x + 16, 628, w - 32, 36, 14);
        A.Place(modes, new ColorRect { Color = A.Rule }, 24, 688, 1112, 1);
        ModeText(modes, "В подготовке проверьте участников цели, сборки и исходные указания. Бой откроется на паузе.",
            24, 698, 714, 50, 15, tint: A.Muted);
        var prepare = A.Place(modes, A.ActionButton("Подготовить этот бой   →", () => PrepareMission(name, plan), AtlasAction.Primary),
            810, 701, 326, 47);
        prepare.Name = "PrepareMatch";
        prepare.TooltipText = "Исходный план этого боя. Прежняя подготовка сохраняется в «Отменить правку».";
    }
}
