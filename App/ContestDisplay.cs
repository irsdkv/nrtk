using Godot;

namespace Nrtk;

public partial class Battle
{
    private static string ContestRole(ContestBrief c) => c.Attacking ? "Атака" : "Оборона";

    private static string ContestTask(ContestBrief c) => c.Kind switch
    {
        BattleKind.Position => c.Attacking ? "Удерживайте круг без защитников." : "Войдите в круг и сорвите захват.",
        BattleKind.Endurance => c.Attacking ? "Захватите круг или уничтожьте все цели."
            : "Сорвите захват и спасите одну из машин.",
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

    private static string ContestNeed(GoalBrief goal) => goal.Function switch
    {
        FunctionKind.Drive => "нужен привод",
        FunctionKind.Camera => "нужен датчик",
        FunctionKind.Payload => "нужна нагрузка и заряд",
        FunctionKind.Controller => "нужен контроллер",
        FunctionKind.Radio => "нужна связь",
        _ => throw new ArgumentOutOfRangeException(nameof(goal))
    };

    // Truncate to tenths so a near-complete hold never reads as a capture.
    private static string CaptureProgress(ContestBrief c) =>
        $"{c.Progress.HeldUs / 100_000 / 10m:0.#}/{c.CaptureSeconds} с подряд";

    private string ContestStatus(GoalBrief goal, string? actor)
    {
        var c = goal.Contest!;
        if (c.Kind == BattleKind.Elimination) return "Потеря связи не означает уничтожение.";
        if (c.Kind is BattleKind.Position or BattleKind.Endurance)
        {
            var last = episode.CaptureHistory(actor).LastOrDefault();
            return last?.Stage switch
            {
                CaptureStage.Started => $"Судья · захват с {Seconds(last.TimeUs)} · {CaptureProgress(c)}",
                CaptureStage.Reset => $"Судья · сброс в {Seconds(last.TimeUs)} · {CaptureProgress(c)}",
                _ => $"Судья · захват не идёт · нужно {c.CaptureSeconds} с подряд"
            };
        }
        string state = c.Progress.Flag switch
        {
            FlagState.AtBase => "Флаг на базе обороны",
            FlagState.Dropped => "Флаг на земле",
            FlagState.Carried => c.Carrying ? "По снимку флаг у вас" : "Флаг у атаки",
            FlagState.Delivered => "Флаг доставлен",
            _ => throw new ArgumentOutOfRangeException(nameof(goal))
        };
        return $"{state} · {ContestNeed(goal)}";
    }

    private void ContestObjective(RichTextLabel text, GoalBrief goal, long durationUs, string? actor)
    {
        var contest = goal.Contest!;
        string roleName = ContestRole(contest);
        string title, detail;
        string hint = "";
        if (episode.Finished)
        {
            var outcome = episode.Results.Single(o => o.Side == goal.Side);
            title = $"{roleName}   ·   {(outcome.Achieved ? "Победа" : "Поражение")}";
            if (episode.EndedEarly) title += "   ·   досрочно";
            detail = outcome.Reason;
            hint = $"Время боя   ·   {Seconds(episode.NowUs)} из {Seconds(durationUs)}";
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
            string time = $"{seconds / 60:00}:{seconds % 60:00}";
            if (contest.Kind is BattleKind.Position or BattleKind.Endurance)
            {
                title = $"{mode} · {ContestNeed(goal)} · ещё {time}";
                string clock = ContestStatus(goal, actor);
                hint = contest.ParticipationRule ?? $"{GoalCondition(goal.Function)}\n" +
                    "Учитываются машины из задания на земле, пока нужная функция доступна.\n" +
                    "В круге нужна хотя бы одна машина атаки и ни одной машины обороны.\n" +
                    "Иначе отсчёт сбрасывается. Метки на карте показывают отдельные замеры.";

                // Leave all three lines visible even for long custom matches.
                if (bold.GetStringSize(title, fontSize: 15).X > text.Size.X)
                    title = $"{mode} · осталось {time}";
                if (AtlasUi.Body.GetStringSize(clock, fontSize: 15).X > text.Size.X)
                {
                    hint = clock + "\n" + hint;
                    clock = $"Судья · {CaptureProgress(contest)}";
                }
                detail = $"{roleName} · {ContestTask(contest)}\n{clock}";
            }
            else
            {
                title = $"{roleName} · {mode} · осталось {time}";
                detail = contest.Carrying && view?.Brief.Directive != null && perspectives[role]?.Program == ProgramSpec.Reference
                    ? "По снимку флаг у вас. Вернитесь на базу атаки.\nМаршрут мешает? «Снять указание»."
                    : $"{ContestTask(contest)}\n{ContestStatus(goal, actor)}";
            }
        }
        if (text.TooltipText != hint) text.TooltipText = hint;
        if (text.GetParsedText() == title + "\n" + detail) return;
        text.Clear();
        text.PushFont(bold);
        text.AddText(title + "\n");
        text.Pop();
        text.AddText(detail);
    }
}
