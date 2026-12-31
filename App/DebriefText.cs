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
}
