using static System.FormattableString;

namespace Nrtk;

internal sealed partial class Staff
{
    // Service duration uses the person's load and time of day at admission.
    // A later clock boundary never recomputes a job that already started.
    private static long Duration(long baseUs, double factor) => checked((long)Math.Ceiling(baseUs * factor));

    public string? FindWorker(string side, string? vehicle, long baseDurationUs,
        long handoverUs = 0, string? previousWorker = null, string? requested = null) =>
        Workers(side, vehicle, baseDurationUs, handoverUs, previousWorker).FirstOrDefault(id => requested == null || requested == id);

    public IEnumerable<string> Workers(string side, string? vehicle, long baseDurationUs,
        long handoverUs, string? previousWorker)
    {
        foreach (var p in people.Values)
        {
            var s = p.Data;
            if (s.Side != side || s.Vehicle != vehicle || !p.Profile.Technician ||
                p.Duties != 0 || s.Duty != Duty.Waiting || s.InStock || s.Reservation != null) continue;
            if (handoverUs == 0 && previousWorker != null && s.Id != previousWorker) continue;
            if (p.Rest == null) { yield return s.Id; continue; }
            long available = p.Rest.StartUs - now();
            // A split shift must leave some productive time after receiving the job.
            if (handoverUs == 0 ? Duration(baseDurationUs, Multiplier(p).Factor) <= available :
                previousWorker == null || previousWorker == s.Id || handoverUs < available) yield return s.Id;
        }
    }

    public bool OnShift(string id) => people[id] is { Duties: 0, Data.Duty: Duty.Working };

    public (long DurationUs, string Calculation) BeginWork(string id, string task, long baseDurationUs)
    {
        var p = people[id];
        var rate = Multiplier(p);
        long duration = Duration(baseDurationUs, rate.Factor);
        p.Data = p.Data with { Job = task };
        Refresh(p);
        string period = rate.Night ? "ночь" : "день";
        string calculation = Invariant($"При назначении · осталось базовой работы {baseDurationUs / 1_000_000m:0.######} с") +
            Invariant($" · по плану без передачи {duration / 1_000_000m:0.######} с\n") +
            Invariant($"Утомление {rate.Fatigue * 100:0.######} % · недосып {rate.Debt * 100:0.######} % · {period} · время ×{rate.Factor:0.#########}");
        return (duration, calculation);
    }

    public bool Working(string id, string task) => people[id].Data.Job == task;

    public void EndWork(string id, string task)
    {
        if (Working(id, task)) Release(id);
    }
}
