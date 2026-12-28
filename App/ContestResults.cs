namespace Nrtk;

public partial class Battle
{
    private static string ContestRetry(BattleKind kind, bool? attacking = null) => kind switch
    {
        BattleKind.Position when attacking == false =>
            "Измените путь одной машины к кругу. Проверьте, успеет ли она прервать захват.",
        BattleKind.Position =>
            "Измените маршрут к кругу. Сравните, сколько времени атака удерживает позицию без защитников.",
        BattleKind.Elimination when attacking == true =>
            "Измените маршрут одной машины атаки. Сравните, удалось ли уничтожить все защищаемые платформы.",
        BattleKind.Elimination =>
            "Измените маршрут одной машины обороны. Проверьте, уцелеет ли хотя бы одна защищаемая платформа.",
        BattleKind.Flag when attacking == false =>
            "Измените путь к базе обороны. Сравните, доставила ли атака флаг и сколько длился бой.",
        BattleKind.Flag =>
            "Измените маршрут к флагу. Сравните, удалось ли его доставить и сколько длился бой.",
        BattleKind.Endurance when attacking == true =>
            "Измените путь одной машины атаки к кругу. Сравните время сопротивления и потери техники.",
        BattleKind.Endurance =>
            "Измените состав обороны в пределах бюджета. Сравните время сопротивления и потери техники.",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static string SurvivalVerdict(GoalBrief goal, Outcome outcome)
    {
        var contest = goal.Contest!;
        string verdict = $"Судья   ·   {outcome.Reason}";
        // Capture takes precedence in Endurance. A win there need not imply any destruction.
        bool captured = contest.Kind == BattleKind.Endurance &&
            contest.Progress.HeldUs >= contest.CaptureSeconds * 1_000_000L;
        bool attackWon = contest.Attacking == outcome.Achieved;
        if (!attackWon || captured) return verdict;

        // A defender may know only its own subset of the protected machines.
        if (!contest.Attacking)
            verdict += $"\nУничтоженные машины из вашей задачи   ·   {string.Join(", ", goal.Vehicles)}";
        return verdict + "\nСудья не указывает причину и место уничтожения.";
    }

    private void ContestFacts(BattleKind kind, string reason, long durationUs, Action<string> title, Action<string> line)
    {
        line(reason);
        string time = kind == BattleKind.Endurance ? "Время сопротивления" : "Время боя";
        title($"{time}   ·   {Seconds(episode.NowUs)} из {Seconds(durationUs)}");
        if (kind != BattleKind.Endurance || episode.PlayerScore is not { } score) return;

        // The final scoreboard is always relative to the budgeted side, even in another role.
        title($"Потери техники и оборудования   /   оборона «{score.Side}»");
        line($"У атаки   ·   {score.Destroyed} кр.");
        line($"У обороны   ·   {score.Lost} кр.");
        line("Каждая деталь учитывается один раз, если её впервые вывел из строя противник. Людей и их труд в кредитах не оценивают. Стоимость потерь не определяет победу.");
    }

    private void CaptureTimeline(BattleKind kind, string? actor, Action<string> title, Action<string> line)
    {
        if (kind is not (BattleKind.Position or BattleKind.Endurance)) return;
        var notices = episode.CaptureHistory(actor);
        if (notices.Length == 0)
        {
            line("Нет доступных отметок судьи о захвате.");
            return;
        }

        title("Захват   ·   последние отметки судьи");
        // The first reset may predate the oldest retained start.
        string start = "";
        foreach (var notice in notices)
        {
            string at = Seconds(notice.TimeUs);
            if (notice.Stage == CaptureStage.Started)
            {
                start = $"{at} — начало   →   ";
                continue;
            }
            string result = notice.Stage == CaptureStage.Completed ? "позиция взята" : "сброс";
            line($"{start}{at} — {result}");
            start = "";
        }
        if (start.Length != 0) line(start + "к концу боя захват не завершён");
    }

    // Flag and elimination have no per-vehicle zone evidence. Use only received telemetry.
    private static string LastContestSample(ActorView actor)
    {
        var sample = actor.Self;
        var received = actor.SelfReceivedUs;
        foreach (var peer in actor.Peers)
            if (received == null || peer.ReceivedUs > received)
            {
                sample = peer.State;
                received = peer.ReceivedUs;
            }
        if (sample == null || received == null) return "Телеметрия не получена.";
        bool old = actor.NowUs - sample.SampleUs >= actor.Assignment!.MaxAgeUs;
        return $"{sample.Vehicle}   ·   замер {Seconds(sample.SampleUs)}   ·   получено {Seconds(received.Value)}" +
            (old ? "   ·   устарел" : "");
    }
}
