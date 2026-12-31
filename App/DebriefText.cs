namespace Nrtk;

// Keep the public verdict and a dated observation separate: neither is a causal explanation.
internal static class DebriefText
{
    internal static string Clock(long us)
    {
        long seconds = us / 1_000_000;
        return seconds < 3600 ? $"{seconds / 60:00}:{seconds % 60:00}"
            : $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}";
    }

    internal static string? CaptureStory(IEnumerable<CaptureNotice> history)
    {
        var notices = history.ToArray();
        if (notices.Length == 0) return null;
        var reset = notices.LastOrDefault(n => n.Stage == CaptureStage.Reset);
        var last = notices[^1];
        var start = notices.LastOrDefault(n => n.Stage == CaptureStage.Started &&
            (reset == null || n.TimeUs > reset.TimeUs));
        List<string> lines = [];
        if (reset != null) lines.Add($"{Clock(reset.TimeUs)} — отсчёт прерван.");
        if (last.Stage == CaptureStage.Completed)
            lines.Add(start == null ? $"{Clock(last.TimeUs)} — позиция взята."
                : $"{Clock(start.TimeUs)} → {Clock(last.TimeUs)} — непрерывный захват, позиция взята.");
        else if (start != null)
            lines.Add($"{Clock(start.TimeUs)} — новая попытка. До конца боя не завершена.");
        else if (reset != null)
            lines.Add("После сброса завершённого захвата не было.");
        if (last.Stage == CaptureStage.Completed)
            lines.Add("Состав круга в этих отметках не указан.");
        else if (reset != null)
            lines.Add("Причина сброса и состав круга здесь не сообщаются.");
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    internal static bool EmptyCaptureWeapon(GoalBrief? goal, string vehicle, Telemetry? sample, long? receivedUs) =>
        goal is { Function: FunctionKind.Drive, Contest.Kind: BattleKind.Position or BattleKind.Endurance } &&
        goal.Vehicles.Contains(vehicle) && sample is { HasPayload: true, Charges: 0, Drive: true, Ground: not null, Flight: null } &&
        sample.Vehicle == vehicle && receivedUs != null;

    internal static bool RepeatPersonalDirective(GoalBrief? goal, ActorBrief? brief, bool quickDefense) =>
        !quickDefense && goal?.Contest?.Kind is BattleKind.Position or BattleKind.Endurance &&
        brief?.Directive?.Author == TextAuthor.Player;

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

    internal static string HistoricalReading(GoalEvidence sample, FunctionKind function, bool includeVehicle = false)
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
        string finding = state.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase) ? state : $"{name}: {state}";
        return (includeVehicle ? $"{sample.Vehicle} · " : "") + $"{position} · {finding}" +
            (function == FunctionKind.Payload && sample.Charges is { } charges ? $" · зарядов {charges}" : "");
    }

}
