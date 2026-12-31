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
    }
}
