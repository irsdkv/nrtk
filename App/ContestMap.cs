using Godot;

namespace Nrtk;

public partial class Battle
{
    private static SummaryMark HomeZone(Point center, double radius) =>
        new(SummaryKind.Zone, center, radius, "База атаки", Bronze);

    // A moving flag has no public position. The two bases remain visible after pickup.
    private static IEnumerable<SummaryMark> Site(Point center, double radius, BattleKind? kind, ContestProgress? progress)
    {
        if (kind == BattleKind.Elimination) yield break;
        if (kind == BattleKind.Flag)
        {
            yield return new(SummaryKind.Zone, center, radius, "База обороны", Bronze, Flag: progress?.Flag == FlagState.AtBase);
            if (progress?.DroppedAt is { } drop)
                yield return new(SummaryKind.Zone, drop, radius, "Флаг выпал", Bronze, Flag: true);
        }
        else yield return new(SummaryKind.Zone, center, radius, kind == null ? "Зона цели" : "Позиция", Bronze);
    }

    private static IEnumerable<SummaryMark> KnownZones(GoalBrief goal)
    {
        var contest = goal.Contest;
        if (contest?.Home is { } home) yield return HomeZone(home, contest.HomeRadiusM);
        foreach (var site in Site(goal.Center, goal.RadiusM, contest?.Kind, contest?.Progress)) yield return site;
    }

    private static IEnumerable<SummaryMark> WorldZones(Episode episode)
    {
        var scenario = episode.Scenario;
        var kind = scenario.Contest?.Kind;
        foreach (var goal in scenario.Goals.Where(scenario.UsesGoalArea).DistinctBy(g => (g.Center, g.RadiusM)))
        {
            if (kind == BattleKind.Flag && goal.Side == scenario.EndWhen)
                yield return HomeZone(goal.Center, goal.RadiusM);
            else
                foreach (var site in Site(goal.Center, goal.RadiusM, kind, episode.Contest)) yield return site;
        }
    }

    // The referee confirms a fresh report to this controller. A retained position
    // from an older navigation fix cannot locate the flag in that report.
    private static Telemetry? ReportedCarrier(ActorView recipient) =>
        recipient.Objective?.Contest?.Carrying == true && recipient.Self is { NavigationAvailable: true } sample &&
        PositionTime(sample) == sample.SampleUs ? sample : null;

    private Point? WorldCarrier() =>
        episode.Contest?.Flag is FlagState.Carried or FlagState.Delivered ? episode.ResearchFlag() : null;

    private static Vector2 DrawZone(MapPlane plane, SummaryMark zone, List<Rect2> occupied)
    {
        var anchor = plane.Objective(zone.Center, zone.Radius);
        if (zone.Flag) DrawPennant(plane, zone.Center, occupied);
        return anchor;
    }

    private static void DrawPennant(MapPlane plane, Point position, List<Rect2> occupied)
    {
        var canvas = plane.Canvas;
        var foot = plane.At(position);
        var tip = foot + new Vector2(0, foot.Y < 40 ? 37 : -37);
        float dx = tip.X > canvas.Size.X - 26 ? -22 : 22;
        float dy = tip.Y > foot.Y ? -14 : 14;
        Vector2[] cloth = [tip, tip + new Vector2(dx, 0), tip + new Vector2(dx * .7f, dy / 2),
            tip + new Vector2(dx, dy), tip + new Vector2(0, dy)];
        canvas.DrawLine(foot, tip, AtlasUi.White, 5, true);
        canvas.DrawLine(foot, tip, Ink, 2, true);
        canvas.DrawColoredPolygon(cloth, AtlasUi.Gold);
        canvas.DrawPolyline([.. cloth, tip], AtlasUi.White, 1.5f, true);
        occupied.Add(new Rect2(tip, new Vector2(dx, dy)).Abs().Grow(2));
    }
}
