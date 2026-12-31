namespace Nrtk;

public enum BattleActionKind { Release, Impact, Miss, Area }
public enum EffectMiss { Obstructed, Spread, Empty }

public sealed record EffectPresentation(BattleActionKind Kind, Transform3? At,
    string? Target = null, string? Part = null, Transform3? TargetAt = null,
    PartHealth? Before = null, PartHealth? After = null, EffectMiss? Miss = null);

public sealed record BattleAction(long Number, long TimeUs, long DueUs, BattleActionKind Kind,
    string Source, long CommandId, string? Part, string? Load, Transform3 Origin, Point Aim,
    EffectPresentation? Effect = null);

public sealed record ConditionFault(string Part, string Name, PartKind Kind,
    System.Collections.Immutable.ImmutableArray<FunctionKind> Functions, bool Damaged,
    bool Destroyed, long OutageUntilUs);

public sealed record MachineCondition(bool Destroyed, double HullFraction, int DamagedParts,
    int DestroyedParts, long OutageUntilUs)
{
    public System.Collections.Immutable.ImmutableArray<ConditionFault> Faults { get; init; } = [];
}

public sealed record ReportedRelease(long TimeUs, long SampleUs, Pose Pose, double ErrorM, string Part, string Load);

public static class BattlePresentation
{
    // A timed load is spent on acceptance. Conditional preparation and engineering
    // work do not prove a shot; stale results or an unobserved ammo change do not either.
    public static ReportedRelease? ConfirmedRelease(Telemetry before, Telemetry after)
    {
        if (before.Vehicle != after.Vehicle || after.Sequence <= before.Sequence ||
            after.LastResult is not { Accepted: true, Part: { } part, Load: { } load } result ||
            result.AtUs < before.SampleUs || result.AtUs > after.SampleUs ||
            !after.NavigationAvailable) return null;
        // Sampling and immediate acceptance can share an instant. The accepted
        // command must still be new; later consumption cannot replay its result.
        if (before.LastResult is { Accepted: true } seen &&
            seen.CommandId == result.CommandId && seen.AtUs == result.AtUs) return null;
        var current = after.Devices.FirstOrDefault(d => d.Function == FunctionKind.Payload &&
            d.Part == part && d.Load == load);
        var previous = before.Devices.FirstOrDefault(d => d.Function == FunctionKind.Payload &&
            d.Part == part && d.Load == load);
        if (current == null || previous == null || current.Use != null || current.WorkReachM > 0 ||
            current.Charges >= previous.Charges) return null;
        return new(result.AtUs, after.SampleUs, after.Pose, after.ErrorM, part, load);
    }
}

public sealed partial class Episode
{
    public const long ActionVisibilityUs = 3_000_000;
    private readonly List<BattleAction> battleActions = [];
    private long nextBattleAction;

    public IReadOnlyList<BattleAction> ResearchActions
    {
        get
        {
            RequireResearchPresentation();
            return battleActions.Where(a => NowUs - a.TimeUs <= ActionVisibilityUs).ToArray();
        }
    }

    public MachineCondition ResearchCondition(string vehicle)
    {
        RequireResearchPresentation();
        var unit = Unit(vehicle);
        var root = unit.Design.Root;
        var health = unit.Payload.Capture().Parts;
        // Cargo is expendable stock, not the machine's working equipment.
        var parts = unit.Design.Parts.Where(p => !unit.Design.InCargo(p.Id)).ToArray();
        return new(health[root.Id].Durability == 0,
            health[root.Id].Durability / root.Profile.Resistance.Durability,
            parts.Count(p => health[p.Id].Durability < p.Profile.Resistance.Durability),
            parts.Count(p => health[p.Id].Durability == 0), parts.Max(p => health[p.Id].OutageUntilUs))
        {
            Faults = [.. parts.Where(p => health[p.Id].Durability < p.Profile.Resistance.Durability ||
                    health[p.Id].OutageUntilUs > NowUs)
                .Select(p => new ConditionFault(p.Id, p.Profile.Name, p.Profile.Kind, [.. p.Profile.Functions],
                    health[p.Id].Durability < p.Profile.Resistance.Durability,
                    health[p.Id].Durability == 0, health[p.Id].OutageUntilUs))]
        };
    }

    private void RequireResearchPresentation()
    {
        if (PlayerSide != null) throw new InvalidOperationException("Расчётные события доступны исследователю.");
    }

    private void PresentRelease(PendingEffect effect)
    {
        AddBattleAction(effect, BattleActionKind.Release, NowUs);
    }

    private void PresentEffect(PendingEffect effect, EffectPresentation result) =>
        AddBattleAction(effect, result.Kind, effect.DueUs, result);

    private void AddBattleAction(PendingEffect effect, BattleActionKind kind, long timeUs, EffectPresentation? result = null)
    {
        battleActions.RemoveAll(a => timeUs - a.TimeUs > ActionVisibilityUs);
        if (battleActions.Count == 128) battleActions.RemoveAt(0);
        battleActions.Add(new(++nextBattleAction, timeUs, effect.DueUs, kind, effect.Command.Vehicle,
            effect.Command.Id, effect.Command.Part, effect.Command.Load,
            new(effect.Origin.X, effect.Origin.Y, effect.OriginZ ?? Terrain.HeightAt(effect.Origin) + 1),
            effect.Command.Target, result));
    }
}
