using System.Globalization;

namespace Nrtk;

internal enum UnitCondition { Unknown, Intact, Damaged, Lost }
internal enum VitalsFaultKind { Damaged, Destroyed, Temporary, Unavailable }
internal sealed record VitalsFault(string Tag, string Detail, VitalsFaultKind Kind);

// A presentation of one current researcher reading OR one delivered sample.
// It holds no world reference and never estimates a missing capacity or cause.
internal sealed record VehicleVitals(UnitCondition Condition, bool StructureKnown,
    bool? HasPayload, int? Ammo, bool? HasBattery, long? EnergyUj,
    long? SampleUs, bool Stale, VitalsFault[] Faults, double? HullFraction = null)
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    internal bool EmptyAmmo => HasPayload == true && Ammo == 0;
    internal bool EmptyEnergy => HasBattery == true && EnergyUj == 0;
    internal bool Temporary => Faults.Any(f => f.Kind == VitalsFaultKind.Temporary);
    internal bool Unavailable => Faults.Any(f => f.Kind == VitalsFaultKind.Unavailable);
    internal string AmmoShort => HasPayload switch { false => "—", true => Ammo?.ToString() ?? "?", _ => "?" };
    internal string EnergyShort => HasBattery switch
    {
        false => "—", true when EnergyUj is { } energy => ShortEnergy(energy), _ => "?"
    };
    internal string Resources => (HasPayload switch
    {
        false => "Нет нагрузки", true when Ammo is { } ammo => $"Заряды: {ammo}", _ => "Заряды неизвестны"
    }) + " · " + (HasBattery switch
    {
        false => "Без батареи", true when EnergyUj is { } energy =>
            $"Батарея: {(energy / 3.6e9m).ToString("g5", Russian)} Вт·ч", _ => "Энергия неизвестна"
    });
    internal string Summary => Condition switch
    {
        UnitCondition.Lost => "Машина выведена из строя",
        UnitCondition.Damaged when StructureKnown => "Повреждения · " + ShortFault,
        UnitCondition.Damaged => "Разрушен узел · корпус неизвестен",
        UnitCondition.Intact when Temporary => "Временный отказ · " + ShortFault,
        UnitCondition.Intact when Unavailable => "Узлы недоступны · " + ShortFault,
        UnitCondition.Intact => "Повреждений нет",
        _ when Unavailable => "Состояние ? · недоступно: " + ShortFault,
        _ => "Повреждения корпуса неизвестны"
    };
    internal string ShortFault
    {
        get
        {
            var tags = Faults.OrderBy(f => f.Tag == "ход" && f.Kind == VitalsFaultKind.Unavailable ? -1 :
                    f.Kind == VitalsFaultKind.Destroyed ? 0 :
                    f.Kind == VitalsFaultKind.Damaged ? 1 : f.Kind == VitalsFaultKind.Temporary ? 2 : 3)
                .Select(f => f.Tag + (f.Kind == VitalsFaultKind.Unavailable ? "?" : ""))
                .Distinct().ToArray();
            return tags.Length == 0 ? "" : tags[0] + (tags.Length > 1 ? "+" : "");
        }
    }

    private static string ShortEnergy(long energy)
    {
        decimal wh = energy / 3.6e9m;
        if (energy == 0) return "0";
        if (wh < 1) return "<1";
        return wh < 1000 ? decimal.Floor(wh).ToString(Russian) :
            (wh / 1000).ToString("0.#", Russian) + "к";
    }

    internal static VehicleVitals Reported(Telemetry? sample, long nowUs, long maxAgeUs)
    {
        if (sample == null) return new(UnitCondition.Unknown, false, null, null, null, null, null, false, []);
        var faults = new List<VitalsFault>();
        if (!sample.Drive && (sample.Ground is not (null or GroundOrder.Off) || sample.Flight != null))
            faults.Add(new("ход", "Ход недоступен · причина не передаётся", VitalsFaultKind.Unavailable));
        if (!sample.Camera && sample.Devices.Any(d => d.Function == FunctionKind.Camera && d.Enabled))
            faults.Add(new("датчик", "Наблюдение недоступно · причина по устройствам", VitalsFaultKind.Unavailable));
        if (sample.HasPayload && sample.Charges > 0 && !sample.Payload)
            faults.Add(new("нагрузка", "Нагрузка недоступна · это не подтверждает повреждение", VitalsFaultKind.Unavailable));
        foreach (var node in sample.Nodes)
            if (node.State == TerminalState.Destroyed)
                faults.Add(new("связь", $"Узел «{node.Part}» разрушен по снимку", VitalsFaultKind.Destroyed));
            else if (node.State == TerminalState.Offline && node.Selected && !node.Stowed)
                faults.Add(new("связь", $"Узел «{node.Part}» недоступен по снимку · причина неизвестна", VitalsFaultKind.Unavailable));
        return new(faults.Any(f => f.Kind == VitalsFaultKind.Destroyed) ? UnitCondition.Damaged : UnitCondition.Unknown,
            false, sample.HasPayload, sample.Charges, sample.HasBattery, sample.EnergyUj,
            sample.SampleUs, nowUs - sample.SampleUs >= maxAgeUs, [.. faults]);
    }

    internal static VehicleVitals Research(Machine machine, MachineCondition state, MapDrawing drawing, long nowUs)
    {
        var faults = new List<VitalsFault>();
        foreach (var part in state.Faults)
        {
            string tag = FaultTag(part);
            if (part.Damaged)
                faults.Add(new(tag, $"«{part.Name}» · {part.Part} · {(part.Destroyed ? "разрушен" : "повреждён")}",
                    part.Destroyed ? VitalsFaultKind.Destroyed : VitalsFaultKind.Damaged));
            if (part.OutageUntilUs > nowUs)
                faults.Add(new(tag, $"«{part.Name}» · {part.Part} · временный отказ до {(part.OutageUntilUs / 1e6).ToString("0.##", Russian)} с",
                    VitalsFaultKind.Temporary));
        }
        bool Has(FunctionKind function) => drawing.Parts.Any(p =>
            (p.Installed || function == FunctionKind.Camera && !p.Cargo && !p.Towed) && p.Functions.Contains(function));
        if (!machine.Drive && machine.Ground != GroundOrder.Off && Has(FunctionKind.Drive) &&
            !faults.Any(f => f.Tag == "ход"))
            faults.Add(new("ход", "Ход недоступен · подробности в диагностике", VitalsFaultKind.Unavailable));
        if (!machine.Camera && Has(FunctionKind.Camera) && !faults.Any(f => f.Tag == "датчик"))
            faults.Add(new("датчик", "Наблюдение недоступно · подробности в диагностике", VitalsFaultKind.Unavailable));
        if (machine.HasPayload && machine.Charges > 0 && !machine.Payload && !faults.Any(f => f.Tag == "нагрузка"))
            faults.Add(new("нагрузка", "Нагрузка недоступна · подробности в диагностике", VitalsFaultKind.Unavailable));
        return new(state.Destroyed ? UnitCondition.Lost : state.DamagedParts > 0 ? UnitCondition.Damaged : UnitCondition.Intact,
            true, machine.HasPayload, machine.Charges, machine.HasBattery, machine.EnergyUj,
            nowUs, false, [.. faults], state.HullFraction);
    }

    private static string FaultTag(ConditionFault fault)
    {
        if (fault.Kind == PartKind.Platform) return "корпус";
        if (fault.Kind is PartKind.Battery or PartKind.Generator or PartKind.Converter) return "питание";
        if (fault.Functions.Contains(FunctionKind.Drive)) return "ход";
        if (fault.Functions.Contains(FunctionKind.Payload)) return "нагрузка";
        if (fault.Functions.Contains(FunctionKind.Camera)) return "датчик";
        if (fault.Functions.Contains(FunctionKind.Radio)) return "связь";
        if (fault.Functions.Contains(FunctionKind.Controller)) return "управл.";
        return fault.Kind is PartKind.Joint or PartKind.Winch ? "механизм" : "узел";
    }
}
