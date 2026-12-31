namespace Nrtk;

// Wording only. A missing/currently unproven class stays generic; the initial
// actor silhouette must not identify a later replacement or its live fault.
internal static class VitalsWords
{
    internal static string Payload(MapDrawing? current) => current?.PayloadKinds is
        MapPayloadKind.Point or MapPayloadKind.Area or (MapPayloadKind.Point | MapPayloadKind.Area)
        ? "орудие" : "модуль";

    internal static string Compact(string tag, MapDrawing? current) => tag is "нагрузка" or "нагрузка?"
        ? Payload(current) : tag.Replace("питание", "пит.").Replace("датчик", "дат.")
            .Replace("механизм", "мех.").Replace("управл.", "упр.");

    internal static string Fault(VitalsFault fault, MapDrawing? current)
    {
        string subject = fault.Tag switch
        {
            "нагрузка" => Payload(current), "ход" => "привод", "связь" => "узел связи",
            "питание" => "узел питания", "управл." => "контроллер", _ => fault.Tag
        };
        bool neuter = subject == "орудие";
        return subject + (fault.Kind switch
        {
            VitalsFaultKind.Destroyed => neuter ? " разрушено" : " разрушен",
            VitalsFaultKind.Damaged => neuter ? " повреждено" : " повреждён",
            VitalsFaultKind.Temporary => ": временный отказ",
            _ => neuter ? " недоступно" : " недоступен"
        });
    }

    internal static VitalsFault? Primary(IEnumerable<VitalsFault> faults) => faults
        .OrderBy(f => f.Tag == "ход" && f.Kind == VitalsFaultKind.Unavailable ? -1 :
            f.Kind == VitalsFaultKind.Destroyed ? 0 : f.Kind == VitalsFaultKind.Damaged ? 1 :
            f.Kind == VitalsFaultKind.Temporary ? 2 : 3).FirstOrDefault();

    internal static string Summary(VehicleVitals reading, MapDrawing? current)
    {
        if (reading.Condition == UnitCondition.Lost) return "Машина выведена из строя";
        if (Primary(reading.Faults) is not { } fault) return reading.Summary;
        string text = Fault(fault, current);
        if (!reading.StructureKnown) text += " · повреждения корпуса неизвестны";
        return char.ToUpperInvariant(text[0]) + text[1..];
    }
}
