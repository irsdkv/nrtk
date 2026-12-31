namespace Nrtk;

static class DebriefChecks
{
    public static void Run()
    {
        Outcome Yes(string side) => new(side, true, "Условия цели выполнены");
        Outcome No(string side) => new(side, false, "Причина не установлена");
        Check.That(DebriefText.Verdict([Yes("Север"), Yes("Юг")], false) == "Обе цели достигнуты" &&
            DebriefText.Verdict([No("Север"), No("Юг")], false) == "Ни одна цель не достигнута" &&
            DebriefText.Verdict([No("Север"), Yes("Юг")], false) == "Цель Синих достигнута",
            "Independent goals must not invent a winner or a draw from their separate assessments.");
        Check.That(DebriefText.Verdict([No("Север"), Yes("Юг")], true) == "Победа Синих" &&
            DebriefText.Verdict([No("Юг")], true) == "Поражение" &&
            DebriefText.Verdict([Yes("Юг")], true) == "Победа" &&
            DebriefText.Verdict([No("Юг")], false) == "Цель не достигнута",
            "A public one-side result and a research winner must keep their actual rule and side.");
        var missing = new GoalEvidence("Атлас", null, null, null, null, null, null, "Телеметрия не получена");
        var other = new GoalEvidence("Дубль", 9, 10, false, true, 1, null, "Вне зоны");
        var own = new GoalEvidence("Атлас", 5, 6, true, false, 0, "Заряды закончились", "В зоне · Заряды закончились");
        var report = new ActorReport("Альфа", No("Север"), null, [missing, other, own], []);
        Check.That(DebriefText.Observation(report, "Атлас") == own &&
            DebriefText.Observation(report with { Evidence = [missing] }, "Атлас") == null &&
            DebriefText.Observation(report with { Evidence = [own with { ReceivedUs = null }] }, "Атлас") == null,
            "The debrief selects a delivered observation and rejects missing or undelivered readings.");
        var attack = new GoalBrief("Север", default, 80, FunctionKind.Drive, ["Атлас"], true)
            { Contest = new(BattleKind.Position, true, 90, new(0)) };
        var defense = attack with { Side = "Юг", Contest = attack.Contest! with { Attacking = false } };
        string failedCapture = DebriefText.Referee(No("Север"), attack, ["Север", "Юг"]);
        Check.That(failedCapture.Contains("Синие удержали позицию") && failedCapture.Contains("90 с подряд") &&
            DebriefText.Referee(Yes("Юг"), defense, ["Север", "Юг"]) == failedCapture &&
            DebriefText.Referee(Yes("Север"), attack, ["Север", "Юг"]).Contains("Красные захватили позицию") &&
            DebriefText.Referee(No("Север"), null, ["Север", "Юг"]) == "Причина не установлена",
            "The same public position outcome must name the actual roles from either side without explaining an unknown objective.");
        Check.That(DebriefText.HistoricalReading(own with { Available = true, Problem = null }, FunctionKind.Drive)
                .Contains("Привод: работал") &&
            DebriefText.HistoricalReading(own with { Problem = null }, FunctionKind.Drive).Contains("Привод: не работал") &&
            DebriefText.HistoricalReading(own, FunctionKind.Payload).Contains("Нагрузка: Заряды закончились") &&
            DebriefText.HistoricalReading(own, FunctionKind.Payload).Contains("зарядов 0"),
            "A dated finding names the observed function and keeps actual payload/charge evidence.");
        var attempt = new[] { new CaptureNotice(4_828_099, CaptureStage.Started),
            new CaptureNotice(5_446_658, CaptureStage.Reset) };
        Check.That(DebriefText.LastCapture(attempt, 720_000_000, 90) is { } last &&
            last.Contains($"{0.6m:0.#} с из 90 с") &&
            DebriefText.LastCapture([attempt[1]], 720_000_000, 90) == null &&
            DebriefText.LastCapture([], 720_000_000, 90) == null &&
            DebriefText.LastCapture([new(1_000_000, CaptureStage.Started)], 3_000_000, 90)!.Contains("2 с из 90 с"),
            "Only a retained public interval can explain the last known attempt; never infer a missing start or call it the longest.");
    }
}
