using System.Text.Json.Serialization;

namespace Nrtk;

public enum FlagState { AtBase, Carried, Dropped, Delivered }

public sealed partial record Telemetry
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CarryingFlag { get; init; }
}

public sealed partial class Episode
{
    // The carrier identity stays in the simulation. A dropped token, unlike a
    // moving carrier, is a public map marker until someone recovers it.
    private sealed record FlagToken(string? Carrier = null, Point? DroppedAt = null);
    private FlagToken? flag;
    private Goal Home => Scenario.Goals[0].Side == Scenario.EndWhen ? Scenario.Goals[0] : Scenario.Goals[1];

    private FlagState? FlagStatus => flag switch
    {
        null => null,
        { Carrier: { } id } => (NowUs < Scenario.DurationUs || !Cycle.Opened) &&
            Unit(id).Pose.Position.DistanceTo(Home.Center) <= Home.RadiusM
            ? FlagState.Delivered : FlagState.Carried,
        { DroppedAt: not null } => FlagState.Dropped,
        _ => FlagState.AtBase
    };

    public Point? ResearchFlag()
    {
        if (PlayerSide != null) throw new InvalidOperationException("Положение флага доступно исследователю.");
        if (flag == null) return null;
        return flag.Carrier is { } id ? Unit(id).Pose.Position : flag.DroppedAt ?? Scenario.DefendedGoal.Center;
    }

    private FlagToken SettleFlag(FlagToken token)
    {
        var attack = sideGoals[Scenario.EndWhen!];
        var defense = sideGoals[Scenario.DefendedGoal.Side];
        if (token.Carrier is { } id)
        {
            var carrier = Unit(id);
            if (Eligible(carrier, attack)) return token;
            // Going off the playable surface returns the token to its base.
            token = new(DroppedAt: Grounded(carrier) ? carrier.Pose.Position : null);
        }

        // Resolve a return before pickup. Check the original site too, so
        // settling an unchanged instant again cannot grant a second action.
        var point = token.DroppedAt ?? defense.Center;
        if (Touching(defense, point) != null)
        {
            if (token.DroppedAt == null) return token;
            token = new();
            point = defense.Center;
            if (Touching(defense, point) != null) return token;
        }
        return Touching(attack, point) is { } next ? new(next) : token;
    }

    private void UpdateFlag()
    {
        var next = SettleFlag(flag!);
        if (next == flag) return;
        flag = next;
        string detail = next switch
        {
            { Carrier: not null } => "Флаг поднят",
            { DroppedAt: not null } => "Флаг потерян на поле",
            _ => "Флаг возвращён на исходную точку"
        };
        journal.Add(NowUs, "flag", Scenario.EndWhen!, detail);
    }

    private void RestoreFlag(FlagToken? saved)
    {
        if ((flag == null) != (saved == null))
            throw new InvalidDataException("Состояние флага не соответствует виду боя.");
        if (saved == null) return;
        if (saved.Carrier is { } id && (saved.DroppedAt != null || !ContestVehicles(sideGoals[Scenario.EndWhen!]).Contains(id)) ||
            saved.DroppedAt is { } p && (!Terrain.HasSupport(p) || Terrain.SurfaceAt(p) == SurfaceKind.Water) ||
            SettleFlag(saved) != saved)
            throw new InvalidDataException("Проверьте носителя и положение флага.");
        flag = saved;
    }
}
