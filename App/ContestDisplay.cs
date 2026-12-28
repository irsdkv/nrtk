using Godot;

namespace Nrtk;

public partial class Battle
{
    private static string ContestRole(ContestBrief c) => c.Attacking ? "Атака" : "Оборона";

    private static string ContestTask(ContestBrief c) => c.Kind switch
    {
        BattleKind.Position => c.Attacking ? "Держите круг без защитников." : "Войдите в круг, чтобы сорвать захват.",
        BattleKind.Endurance => c.Attacking ? "Захватите круг или уничтожьте все цели."
            : "Сорвите захват и спасите хотя бы одну машину.",
        BattleKind.Elimination => c.Attacking ? "Уничтожьте все защищаемые платформы."
            : "Сохраните хотя бы одну платформу.",
        BattleKind.Flag when c.Progress.Flag == FlagState.Dropped => c.Attacking
            ? "Подберите флаг у метки и везите домой." : "Коснитесь флага, чтобы вернуть его на базу.",
        BattleKind.Flag when c.Progress.Flag == FlagState.Carried => c.Attacking
            ? "Доставьте флаг на базу атаки." : "Не дайте довезти флаг до базы атаки.",
        BattleKind.Flag => c.Attacking ? "Заберите флаг и доставьте на базу атаки."
            : "Охраняйте флаг в круге базы обороны.",
        _ => throw new ArgumentOutOfRangeException(nameof(c))
    };

    private static string ContestStatus(GoalBrief goal)
    {
        var c = goal.Contest!;
        if (c.Kind == BattleKind.Elimination) return "Потеря связи не означает уничтожение.";
        // Truncate to tenths so a near-complete hold never reads as a capture.
        string state = c.Progress.Flag switch
        {
            FlagState.AtBase => "Флаг на базе обороны",
            FlagState.Dropped => "Флаг на земле",
            FlagState.Carried => c.Carrying ? "По снимку флаг у вас" : "Флаг у атаки",
            FlagState.Delivered => "Флаг доставлен",
            _ => $"Захват {c.Progress.HeldUs / 100_000 / 10m:0.#} / {c.CaptureSeconds} с подряд"
        };
        string need = goal.Function switch
        {
            FunctionKind.Drive => "нужен привод",
            FunctionKind.Camera => "нужен датчик",
            FunctionKind.Payload => "нужна нагрузка и заряд",
            FunctionKind.Controller => "нужен контроллер",
            FunctionKind.Radio => "нужна связь",
            _ => throw new ArgumentOutOfRangeException(nameof(goal))
        };
        return $"{state} · {need}";
    }

    private void ContestObjective(RichTextLabel text, GoalBrief goal, long durationUs)
    {
        var contest = goal.Contest!;
        string roleName = ContestRole(contest);
        string title, detail;
        if (episode.Finished)
        {
            var outcome = episode.Results.Single(o => o.Side == goal.Side);
            title = $"{roleName}   ·   {(outcome.Achieved ? "Победа" : "Поражение")}   ·   {Seconds(episode.NowUs)}";
            detail = outcome.Reason;
        }
        else
        {
            long seconds = (long)Math.Ceiling((durationUs - episode.NowUs) / 1_000_000m);
            string mode = contest.Kind switch
            {
                BattleKind.Position => "Позиция", BattleKind.Endurance => "Истощение",
                BattleKind.Elimination => contest.Attacking ? "Уничтожение" : "Выживание",
                _ => "Похищение флага"
            };
            title = $"{roleName} · {mode} · осталось {seconds / 60:00}:{seconds % 60:00}";
            detail = contest.Carrying && view?.Brief.Directive != null && perspectives[role]?.Program == ProgramSpec.Reference
                ? "По снимку флаг у вас. Вернитесь на базу атаки.\nМаршрут мешает? «Снять указание»."
                : $"{ContestTask(contest)}\n{ContestStatus(goal)}";
        }
        if (text.GetParsedText() == title + "\n" + detail) return;
        text.Clear();
        text.PushFont(bold);
        text.AddText(title + "\n");
        text.Pop();
        text.AddText(detail);
    }
}
