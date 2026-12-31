namespace Nrtk;

// Keep the public verdict and a dated observation separate: neither is a causal explanation.
internal static class DebriefText
{
    internal static string Verdict(IReadOnlyList<Outcome> results, bool contest)
    {
        if (results.Count == 1)
            return contest ? results[0].Achieved ? "Победа" : "Поражение"
                : results[0].Achieved ? "Цель достигнута" : "Цель не достигнута";
        if (contest)
            return "Победа " + TeamPresentation.Genitive(results.Single(r => r.Achieved).Side);
        var achieved = results.Where(r => r.Achieved).ToArray();
        return achieved.Length switch
        {
            0 => "Ни одна цель не достигнута",
            1 => "Цель " + TeamPresentation.Genitive(achieved[0].Side) + " достигнута",
            _ => "Обе цели достигнуты"
        };
    }

    internal static GoalEvidence? Observation(ActorReport report, string vehicle) =>
        report.Evidence.Where(e => e.SampleUs != null && e.ReceivedUs != null)
            .OrderByDescending(e => e.Vehicle == vehicle)
            .ThenByDescending(e => e.Available == false || e.InArea == false)
            .ThenByDescending(e => e.SampleUs).FirstOrDefault();

    internal static string Referee(Outcome outcome, GoalBrief? objective, IEnumerable<string> sides)
    {
        if (objective?.Contest is not { } contest) return outcome.Reason;
        string other = sides.Single(side => side != outcome.Side);
        string attack = TeamPresentation.Name(contest.Attacking ? outcome.Side : other);
        string defense = TeamPresentation.Name(contest.Attacking ? other : outcome.Side);
        bool attackWon = contest.Attacking == outcome.Achieved;
        if (contest.Kind == BattleKind.Position)
            return attackWon ? $"{attack} захватили позицию: {contest.CaptureSeconds} с подряд без защитников."
                : $"{defense} удержали позицию. {attack} не завершили захват: нужны {contest.CaptureSeconds} с подряд без защитников.";
        string winner = TeamPresentation.Genitive(outcome.Achieved ? outcome.Side : other);
        return $"Победа {winner}. {outcome.Reason}";
    }

    internal static string HistoricalReading(GoalEvidence sample, FunctionKind function)
    {
        string position = sample.InArea switch
        {
            true => "В зоне", false => "Вне зоны", null => "Положение относительно зоны неизвестно"
        };
        var (name, available, unavailable) = function switch
        {
            FunctionKind.Drive => ("Привод", "работал", "не работал"),
            FunctionKind.Camera => ("Датчик", "работал", "не работал"),
            FunctionKind.Payload => ("Нагрузка", "была готова", "была недоступна"),
            FunctionKind.Controller => ("Контроллер", "работал", "не работал"),
            FunctionKind.Radio => ("Связь", "была доступна", "была недоступна"),
            _ => throw new ArgumentOutOfRangeException(nameof(function))
        };
        string state = sample.Problem ?? (sample.Available switch
        {
            true => available, false => unavailable, null => "готовность неизвестна"
        });
        return $"{position} · {name}: {state}" +
            (function == FunctionKind.Payload && sample.Charges is { } charges ? $" · зарядов {charges}" : "");
    }

    internal static string? LastCapture(IEnumerable<CaptureNotice> notices, long nowUs, int requiredSeconds)
    {
        long? start = null, last = null;
        foreach (var notice in notices)
        {
            if (notice.Stage == CaptureStage.Started) start = notice.TimeUs;
            else
            {
                if (start is { } since) last = notice.TimeUs - since;
                start = null;
            }
        }
        if (start is { } ongoing) last = nowUs - ongoing;
        return last is { } elapsed ?
            $"Последняя известная попытка · {elapsed / 100_000 / 10m:0.#} с из {requiredSeconds} с" : null;
    }
}
