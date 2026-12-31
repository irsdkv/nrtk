using System.Text.Json.Serialization;

namespace Nrtk;

public sealed partial class ReferenceProgram
{
    public static string WaypointCharter(Point[] approach, Point[]? returning = null, bool repeat = false)
    {
        if (approach.Concat(returning ?? []).Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
            throw new ArgumentException("Для маршрута нужны конечные координаты.");
        return string.Join("; ", approach.Select(p => FormattableString.Invariant($"Через точку {p.X} {p.Y}"))
            .Concat((returning ?? []).Select(p => FormattableString.Invariant($"Обратно через точку {p.X} {p.Y}")))
            .Concat(repeat ? ["Повторяй маршрут"] : []));
    }

    private sealed record WaypointMemory(Point[] Approach, Point[] Return, bool Repeat,
        int OutIndex = 0, int BackIndex = 0)
    {
        [JsonIgnore] public bool Valid => Approach != null && Return != null &&
            Approach.Concat(Return).All(p => double.IsFinite(p.X) && double.IsFinite(p.Y)) &&
            OutIndex >= 0 && OutIndex <= Approach.Length && BackIndex >= 0 && BackIndex <= Return.Length;
    }

    private static string? PrepareWaypoints(ActorView view, ReferenceIntent intent, ref Memory memory)
    {
        if (!intent.FollowWaypoints || view.Brief.Role is not (ActorRole.Operator or ActorRole.Onboard)) return null;
        var self = view.Self;
        if (self == null || !PositionFresh(view, self.SampleUs, view.SelfReceivedUs) || !self.NavigationAvailable)
            return "Маршрут · ожидаю свежую оценку своего положения";
        if (!self.Drive) return "Маршрут · привод недоступен";
        var state = memory.Waypoints;
        if (state == null || !state.Approach.SequenceEqual(intent.Approach) ||
            !state.Return.SequenceEqual(intent.Return) || state.Repeat != intent.RepeatRoute)
            state = new([.. intent.Approach], [.. intent.Return], intent.RepeatRoute);
        bool returning = view.Objective?.Contest is { Kind: BattleKind.Flag, Carrying: true };
        var route = returning ? state.Return : state.Approach;
        int index = returning ? state.BackIndex : state.OutIndex;
        while (index < route.Length && self.Pose.Position.DistanceTo(route[index]) <= 1) index++;
        if (!returning && state.Repeat && route.Length > 0 && index == route.Length &&
            self.Pose.Position.DistanceTo(intent.Destination) <= 1)
            index = 0;
        state = returning ? state with { BackIndex = index } : state with { OutIndex = index };
        memory = memory with { Waypoints = state };
        if (index == route.Length) return null;
        intent.WaypointDestination(route[index]);
        return returning ? "Маршрут · возвращаюсь через заданную точку" : "Маршрут · иду через заданную точку";
    }
}
