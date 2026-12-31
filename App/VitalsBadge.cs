namespace Nrtk;

internal enum VitalsPart { Vehicle, Drive, Gun, Module, Hull, Node }

// One current presentation cue. It neither diagnoses a cause nor estimates a capacity.
internal readonly record struct VitalsBadge(VitalsPart Part, VitalsFaultKind Kind)
{
    internal int Priority => Part == VitalsPart.Vehicle ? -1 : Part == VitalsPart.Drive && Kind == VitalsFaultKind.Unavailable ? 0 :
        (Part == VitalsPart.Node ? 50 : 0) + Severity(Kind) * 10 + (int)Part;

    internal static VitalsBadge? From(VehicleVitals reading, MapDrawing? current)
    {
        if (reading.Stale) return null;
        if (reading.Condition == UnitCondition.Lost && reading.StructureKnown)
            return new(VitalsPart.Vehicle, VitalsFaultKind.Destroyed);
        var fault = reading.Faults.OrderBy(f => f.Tag == "ход" && f.Kind == VitalsFaultKind.Unavailable ? 0 :
            (f.Tag is "механизм" or "узел" ? 50 : 0) + Severity(f.Kind) * 10 + TagPriority(f.Tag)).FirstOrDefault();
        return fault == null ? null : new(PartFor(fault, current), fault.Kind);
    }

    internal bool Matches(VehicleVitals reading, MapDrawing? current)
    {
        if (reading.Stale) return false;
        if (Part == VitalsPart.Vehicle) return reading.StructureKnown && reading.Condition == UnitCondition.Lost;
        foreach (var fault in reading.Faults)
            if (fault.Kind == Kind && PartFor(fault, current) == Part) return true;
        return false;
    }

    private static int Severity(VitalsFaultKind kind) => kind switch
    {
        VitalsFaultKind.Destroyed => 1, VitalsFaultKind.Unavailable => 2,
        VitalsFaultKind.Temporary => 3, _ => 4
    };
    private static int TagPriority(string tag) => tag switch
    {
        "ход" => 0, "нагрузка" => 1, "управл." => 2, "питание" => 3,
        "связь" => 4, "датчик" => 5, "корпус" => 6, _ => 7
    };
    private static VitalsPart PartFor(VitalsFault fault, MapDrawing? current) => fault.Tag switch
    {
        "ход" => VitalsPart.Drive, "корпус" => VitalsPart.Hull,
        "нагрузка" => VitalsWords.Payload(current) == "орудие" && current!.Parts
            .Where(p => !p.Cargo && p.Functions.Contains(FunctionKind.Payload))
            .All(p => p.PayloadKinds is MapPayloadKind.Point or MapPayloadKind.Area or (MapPayloadKind.Point | MapPayloadKind.Area))
            ? VitalsPart.Gun : VitalsPart.Module,
        _ => VitalsPart.Node
    };
}
