namespace Nrtk;

static class VehicleVitalsChecks
{
    public static void Run()
    {
        var sample = new Telemetry("Своя", 7, 10_000_000, new(new(4, 8), 0), 1, 0,
            false, false, false, null, HasPayload: true) { Ground = GroundOrder.Off };
        var empty = VehicleVitals.Reported(sample, sample.SampleUs, 2_000_000);
        Check.That(empty.Condition == UnitCondition.Unknown && empty.Faults.Length == 0 && empty.EmptyAmmo &&
            !empty.EmptyEnergy && empty.EnergyShort == "<1",
            "Empty ammo, deliberate drive-off, absent camera and tiny positive energy do not invent damage or a zero battery.");
        var absent = VehicleVitals.Reported(sample with { HasPayload = false, HasBattery = false }, sample.SampleUs, 1);
        var unknown = VehicleVitals.Reported(null, sample.SampleUs, 1);
        Check.That(absent.AmmoShort == "—" && absent.EnergyShort == "—" && !absent.EmptyAmmo && !absent.EmptyEnergy &&
            unknown.AmmoShort == "?" && unknown.EnergyShort == "?",
            "Not fitted, empty and unknown resources remain distinct without inferred capacities.");
        var unavailable = VehicleVitals.Reported(sample with { Ground = GroundOrder.Go, Charges = 2 },
            sample.SampleUs + 2_000_000, 2_000_000);
        Check.That(unavailable.Stale && unavailable.SampleUs == sample.SampleUs &&
            unavailable.Condition == UnitCondition.Unknown && unavailable.Unavailable &&
            unavailable.Faults.Any(f => f.Tag == "ход") && unavailable.Faults.All(f => f.Kind == VitalsFaultKind.Unavailable),
            "An old report retains its own time; a disabled maneuver or stocked load is unavailable, not proven damaged.");
        var offline = sample with { Nodes = [new("relay", false, true, false, TerminalState.Offline, 0)] };
        var destroyed = offline with { Nodes = [offline.Nodes[0] with { State = TerminalState.Destroyed }] };
        Check.That(VehicleVitals.Reported(offline, sample.SampleUs, 1).Condition == UnitCondition.Unknown &&
            VehicleVitals.Reported(destroyed, sample.SampleUs, 1) is { Condition: UnitCondition.Damaged, StructureKnown: false },
            "Only a delivered typed destroyed-node status proves component destruction; offline does not reveal a cause or hull health.");
        Check.That(!VehicleVitals.Reported(offline with { Nodes = [offline.Nodes[0] with { Selected = false, Stowed = true }] },
                sample.SampleUs, 1).Unavailable,
            "A deliberately stowed or unselected offline remote is not a whole-machine failure.");

        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        using var run = Episode.Load(Read("catalog.json"), Read("pass.json"));
        string before = run.Snapshot();
        var machine = run.Machines.First();
        var state = run.ResearchCondition(machine.Vehicle);
        var drawing = run.ResearchMapDrawing(machine.Vehicle);
        var weapon = drawing with { PayloadKinds = MapPayloadKind.Point };
        var utility = drawing with { PayloadKinds = MapPayloadKind.Clearance };
        var brokenLoad = new VitalsFault("нагрузка", "", VitalsFaultKind.Destroyed);
        Check.That(VitalsWords.Fault(brokenLoad, weapon) == "орудие разрушено" &&
            VitalsWords.Fault(brokenLoad with { Kind = VitalsFaultKind.Damaged }, weapon) == "орудие повреждено" &&
            VitalsWords.Fault(brokenLoad, utility) == "модуль разрушен" &&
            VitalsWords.Fault(brokenLoad, null) == "модуль разрушен" &&
            VitalsWords.Payload(weapon with { PayloadKinds = MapPayloadKind.Point | MapPayloadKind.Clearance }) == "модуль" &&
            VitalsWords.Payload(weapon with { PayloadKinds = MapPayloadKind.Point | MapPayloadKind.SingleUse }) == "модуль",
            "Only a proven current gun class names a gun; utility, mixed, consumed-carrier and unknown classes stay generic with correct Russian agreement.");
        var intact = VehicleVitals.Research(machine, state, drawing, run.NowUs);
        var fault = new ConditionFault("drive", "Привод", PartKind.Drive, [FunctionKind.Drive], false, false, 5_000_000);
        var outage = VehicleVitals.Research(machine, state with { Faults = [fault] }, drawing, run.NowUs);
        var damaged = VehicleVitals.Research(machine, state with { DamagedParts = 1,
            Faults = [fault with { Damaged = true, Destroyed = true, OutageUntilUs = 0 }] }, drawing, run.NowUs);
        Check.That(intact.Condition == UnitCondition.Intact && outage.Condition == UnitCondition.Intact && outage.Temporary &&
            damaged.Condition == UnitCondition.Damaged && !damaged.Temporary && damaged.ShortFault == "ход" &&
            VehicleVitals.Research(machine, state with { Destroyed = true }, drawing, 0).Condition == UnitCondition.Lost,
            "Whole-machine loss, physical subsystem damage and a recoverable failure have different presentations.");
        var gunDamage = intact with { Condition = UnitCondition.Damaged,
            Faults = [new("нагрузка", "", VitalsFaultKind.Damaged)] };
        var gunBadge = VitalsBadge.From(gunDamage, weapon);
        Check.That(gunBadge is { Part: VitalsPart.Gun, Kind: VitalsFaultKind.Damaged } &&
            VitalsBadge.From(gunDamage with { Ammo = 0 }, weapon) == gunBadge &&
            VitalsBadge.From(gunDamage, null)?.Part == VitalsPart.Module &&
            VitalsBadge.From(gunDamage, utility)?.Part == VitalsPart.Module &&
            VitalsBadge.From(gunDamage, weapon with { Parts = [.. weapon.Parts.Select(p =>
                p.Functions.Contains(FunctionKind.Payload) ? p with { PayloadKinds = MapPayloadKind.None } : p)] })?.Part == VitalsPart.Module,
            "Damage keeps its actual severity despite empty stock; only a proven current gun gets a barrel symbol.");
        Check.That(VitalsBadge.From(empty, null) == null && VitalsBadge.From(absent, null) == null &&
            VitalsBadge.From(unknown, null) == null &&
            VitalsBadge.From(empty with { EnergyUj = 0 }, null) == null &&
            VitalsBadge.From(unavailable, null) == null &&
            VitalsBadge.From(unavailable with { Stale = false }, null) is { Part: VitalsPart.Drive, Kind: VitalsFaultKind.Unavailable },
            "Empty/depleted stock, drive-off, absent equipment, unknown and stale data never invent a current destroyed-machine badge.");
        var loss = gunDamage with { Condition = UnitCondition.Lost };
        Check.That(VitalsBadge.From(loss, weapon) is { Part: VitalsPart.Vehicle } &&
            VitalsBadge.From(loss with { Stale = true }, weapon) == null &&
            VitalsBadge.From(loss with { StructureKnown = false }, null)?.Part != VitalsPart.Vehicle &&
            VitalsBadge.From(VehicleVitals.Reported(destroyed, sample.SampleUs, 1), null)?.Part == VitalsPart.Node,
            "Known hull loss wins over component failures; old or delivered node destruction does not become whole-machine loss.");
        var multiple = gunDamage with { Faults = [.. gunDamage.Faults, new("ход", "", VitalsFaultKind.Unavailable)] };
        Check.That(VitalsBadge.From(multiple, weapon)?.Part == VitalsPart.Drive && gunBadge!.Value.Matches(multiple, weapon) &&
            !gunBadge.Value.Matches(intact, weapon) && VitalsBadge.From(intact, weapon) == null &&
            VitalsBadge.From(outage, drawing)?.Kind == VitalsFaultKind.Temporary,
            "Group matching counts the actual fault even behind a stronger cue; repairs and expiry leave no retained badge.");
        Check.That(run.Snapshot() == before, "Reading compact condition and resources must not alter an archive or model decisions.");
    }
}
