namespace Nrtk;

internal enum BattleFeedLane { Common, Red, Blue }

internal static class BattleFeedTeams
{
    internal static BattleFeedLane For(Scenario scenario, Entry entry)
    {
        if (entry.Kind is "position" or "flag" or "technical-end" or "service-report") return BattleFeedLane.Common;
        // Source is a model identity. Never derive affiliation from recipient or authored text.
        var sides = scenario.Actors.Where(a => a.Actor == entry.Source).Select(a => a.Side)
            .Concat(scenario.Vehicles.Where(v => v.Vehicle == entry.Source).Select(v => scenario.SideOf(v.Vehicle)))
            .Concat(scenario.Boards.Where(b => b.Address == entry.Source).Select(b => b.Side))
            .Distinct(StringComparer.Ordinal).Take(2).ToArray();
        if (sides.Length != 1) return BattleFeedLane.Common;
        return TeamPresentation.For(sides[0], scenario.Goals.Select(g => g.Side)).Marker switch
        {
            TeamMarker.Circle => BattleFeedLane.Red, TeamMarker.Hexagon => BattleFeedLane.Blue,
            _ => BattleFeedLane.Common
        };
    }

    internal static string SourceCaption(Scenario scenario, Entry entry) =>
        (entry.Kind is "position" or "flag") && scenario.Goals.Any(g => g.Side == entry.Source)
            ? TeamPresentation.For(entry.Source, scenario.Goals.Select(g => g.Side)).Marker switch
            { TeamMarker.Circle => "Красные", TeamMarker.Hexagon => "Синие", _ => "События боя" }
            : entry.Source;
}
