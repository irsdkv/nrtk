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

    private void QuickDefenseFacts(GoalBrief goal, Outcome outcome, (long Cost, string Roster) start,
        Action<string> title, Action<string> line)
    {
        var plan = episode.Scenario;
        var score = episode.PlayerScore!;
        line(outcome.Achieved
            ? $"Судья   ·   Уцелела хотя бы одна защищаемая платформа. Атака не удержала круг {goal.Contest!.CaptureSeconds} с подряд без защитников."
            : SurvivalVerdict(goal, outcome));
        title($"Время сопротивления   ·   {Seconds(episode.NowUs)} из {Seconds(plan.DurationUs)}");
        title($"Смета обороны на старте   ·   {start.Cost} из {plan.Budget!.Limit} кр.");
        line($"Потери атаки   ·   {score.Destroyed} кр.      Потери обороны   ·   {score.Lost} кр.");
        line(start.Roster);
        line("В круге на земле нужен рабочий привод. Оружие не требуется.");
        line("Заряды и топливо входят только в смету. Потери — стоимость деталей, которые впервые вывел из строя противник. Каждую считаем один раз. Людей и труд не оцениваем. Стоимость потерь не определяет победителя.");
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

public partial class Workshop
{
    internal (long Cost, string Roster)? QuickDefenseStart(Episode played)
    {
        if (!IsQuickDefense(played)) return null;
        // The draft may already be different. Use the lineup and catalog that launched the match.
        var plan = played.Scenario;
        string side = plan.Budget!.Side;
        var roster = plan.Vehicles.Where(v => v.Side == side).Select(v =>
        {
            var model = supplied.Builds.Single(b => b.Id == v.BuildId && b.Version == v.Version);
            return $"{v.Vehicle} — {model.Origin!.Name}";
        });
        return (Prices.Quote(plan, supplied, side).Total, string.Join(" · ", roster));
    }
}
