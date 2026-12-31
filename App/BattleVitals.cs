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

}
