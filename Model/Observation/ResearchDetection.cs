using System.Text.Json.Serialization;

namespace Nrtk;

public sealed record DetectionEvidence(long SampleUs, long ProcessedUs, SensorChannel Channel,
    bool ByOperator, bool TypeKnown, bool AreaKnown, bool BearingKnown);

public sealed record OpponentDetection(long CoverageSinceUs, DetectionEvidence? Last, bool Fresh, bool CompleteHistory);

public sealed partial class Episode
{
    // One latest successful sample per vehicle. This evidence never enters actor
    // knowledge or the event journal and consumes no additional random draws.
    private readonly Dictionary<string, DetectionEvidence> detectedVehicles = [];
    private long detectionCoverageSinceUs;
    private bool completeDetectionHistory = true;
    public const long DetectionFreshUs = Second;

    public OpponentDetection ResearchDetection(string vehicle)
    {
        RequireResearchPresentation();
        _ = Unit(vehicle);
        var last = detectedVehicles.GetValueOrDefault(vehicle);
        return new(detectionCoverageSinceUs, last, last != null && NowUs - last.SampleUs < DetectionFreshUs,
            completeDetectionHistory);
    }

    internal void RecordResearchDetection(string observer, Signal signal, Observation report)
    {
        if (PlayerSide != null || signal.Environmental || report.Environmental || signal.TargetVehicle is not { } id ||
            !machines.TryGetValue(id, out var target) || !machines.TryGetValue(observer, out var receiver) ||
            target.Side == receiver.Side || !sideGoals.ContainsKey(target.Side) || !sideGoals.ContainsKey(receiver.Side)) return;
        var last = detectedVehicles.GetValueOrDefault(id);
        if (last != null && (last.SampleUs > signal.SampleUs ||
                last.SampleUs == signal.SampleUs && last.ProcessedUs > NowUs)) return;
        detectedVehicles[id] = new(signal.SampleUs, NowUs, report.Channel, report.ByOperator,
            report.Type != null, report.Area != null, report.Sector != null);
    }

    private sealed record DetectionState(long SinceUs, bool CompleteHistory, Dictionary<string, DetectionEvidence> Last);
    private sealed partial record SavedBattle
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DetectionState? Detection { get; init; }
    }

    private DetectionState? CaptureResearchDetection() => PlayerSide == null
        ? new(detectionCoverageSinceUs, completeDetectionHistory, new(detectedVehicles)) : null;

    private void RestoreResearchDetection(DetectionState? state)
    {
        // Older archives contain no target provenance. Keep their unavailable
        // prefix explicit; no inference from coordinates, labels or contacts.
        detectionCoverageSinceUs = state?.SinceUs ?? NowUs;
        completeDetectionHistory = state?.CompleteHistory ?? false;
        if (detectionCoverageSinceUs < 0 || detectionCoverageSinceUs > NowUs ||
            completeDetectionHistory && detectionCoverageSinceUs != 0 ||
            state != null && (state.Last == null || state.Last.Any(pair =>
                !machines.ContainsKey(pair.Key) || pair.Value is not { } evidence ||
                evidence.SampleUs < 0 || evidence.SampleUs > evidence.ProcessedUs ||
                evidence.ProcessedUs > NowUs || !Enum.IsDefined(evidence.Channel))))
            throw new InvalidDataException("Неверное время или источник исследовательского обнаружения.");
        if (state != null)
            foreach (var pair in state.Last) detectedVehicles.Add(pair.Key, pair.Value);
    }
}
