namespace Nrtk;

public partial class Battle
{
    private readonly Dictionary<string, (VehicleRow Row, VehicleVitals Vitals)> vitalsReadings = [];
    private Episode? vitalsEpisode;
    private string? vitalsActor;
    private long vitalsUs = -1;

    // The source row, not just model time, identifies a reading: role changes and
    // paused interventions can replace the visible data within the same step.
    private VehicleVitals Vitals(VehicleRow row)
    {
        if (!ReferenceEquals(vitalsEpisode, episode) || vitalsActor != view?.Actor || vitalsUs != episode.NowUs)
        {
            vitalsReadings.Clear();
            vitalsEpisode = episode;
            vitalsActor = view?.Actor;
            vitalsUs = episode.NowUs;
        }
        if (view is { } actor)
            return VehicleVitals.Reported(row.Sample, episode.NowUs, actor.Assignment!.MaxAgeUs);
        if (episode.PlayerSide != null || row.World == null)
            return VehicleVitals.Reported(null, episode.NowUs, 0);
        if (vitalsReadings.TryGetValue(row.Vehicle, out var previous) && ReferenceEquals(previous.Row, row))
            return previous.Vitals;
        var result = VehicleVitals.Research(row.World, episode.ResearchCondition(row.Vehicle),
            episode.ResearchMapDrawing(row.Vehicle), episode.NowUs);
        vitalsReadings[row.Vehicle] = (row, result);
        return result;
    }

    private string VitalsHover(VehicleRow row)
    {
        var reading = Vitals(row);
        string time = reading.SampleUs is not { } sample ? "Нет полученного снимка" : view == null
            ? $"Состояние на {MapTimestamp(sample)}"
            : $"{(reading.Stale ? "Архивный снимок" : "По снимку")} на {MapTimestamp(sample)}";
        string detail = "\n" + time + "\n" + reading.Summary + "\n" + reading.Resources;
        if (reading.HullFraction is { } hull)
            detail += "\nПрочность корпуса: " + (hull is > 0 and < .01 ? "<1%" : $"{hull * 100:0.#}%") +
                ". Остальные узлы — отдельно.";
        foreach (var fault in reading.Faults.Take(5)) detail += "\n" + fault.Detail;
        if (reading.Faults.Length > 5) detail += $"\nЕщё {reading.Faults.Length - 5} состояний узлов · подробности в диагностике";
        return detail;
    }
}
