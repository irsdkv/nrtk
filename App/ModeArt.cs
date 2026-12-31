using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Battle
{
    internal static Control MissionMap(Scenario plan, Catalog catalog, int size)
    {
        var knownSides = plan.Goals.Select(g => g.Side).ToArray();
        var map = new MapBrief(plan.Map, plan.Environment.StartSecond, plan.DurationUs);
        List<SummaryMark> marks = [];
        foreach (var g in plan.Goals.Where(plan.UsesGoalArea))
        {
            if (g.Side == plan.EndWhen) marks.Add(HomeZone(g.Center, g.RadiusM));
            else marks.AddRange(Site(g.Center, g.RadiusM, plan.Contest!.Kind, new(0, FlagState.AtBase)));
        }
        var vehicles = plan.Vehicles.Where(v => (plan.PlayerSide == null || v.Side == plan.PlayerSide) &&
            !MatchRoster.Stored(plan, v) && plan.Contest!.Kind != BattleKind.Endurance).ToArray();
        var homes = new DeploymentGlyphLayout().Positions(plan,new Terrain(plan.Map),new(size,size),vehicles,null);
        foreach (var v in vehicles)
        {
            var build = catalog.Builds.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version);
            var glyph = build == null ? new MapGlyph(null, MapGlyph.Domain.Unknown, MapGlyph.Tool.Unknown)
                : MapGlyph.From(MapDrawing.From(build));
            var icon = new MapIcon(TeamPresentation.For(v.Side, knownSides).Marker, glyph, 22);
            marks.Add(new(SummaryKind.Unit, v.Start.Position, 0, v.Vehicle, TeamSymbols.Color(v.Side, knownSides), Icon: icon, DisplayAt: homes[v.Vehicle]));
        }
        return SummaryMap(new(size, size), map, 0, marks, left: 0);
    }

    internal static Control ModeStamp(Scenario plan, Catalog catalog)
    {
        var knownSides = plan.Goals.Select(g => g.Side).ToArray();
        var art = new TextureRect
        {
            Texture = Relief.Preview(new Terrain(plan.Map)), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, MouseFilter = MouseFilterEnum.Ignore
        };
        var kind = plan.Contest!.Kind;
        if (kind == BattleKind.Elimination)
        {
            var target = plan.Vehicles.First(v => v.Side != plan.EndWhen);
            var build = catalog.Builds.First(b => b.Id == target.BuildId && b.Version == target.Version);
            A.Place(art, MachinePortrait.Create(build), 8, 50, 180, 132);
        }
        art.Draw += () =>
        {
            var c = new Vector2(98, 117);
            art.DrawRect(new Rect2(Vector2.Zero, art.Size), new Color("f5f1e53c"));
            switch (kind)
            {
                case BattleKind.Position:
                    art.DrawCircle(c, 69, new Color("e4ad486e"));
                    for (int i = 0; i < 28; i++)
                        art.DrawArc(c, 69, Mathf.Tau * i / 28, Mathf.Tau * (i + .65f) / 28, 5, Bronze, 3, true);
                    art.DrawDashedLine(new(57, 152), new(129, 94), TeamSymbols.Color(plan.EndWhen, knownSides), 4, 9);
                    Unit(new(57, 152), plan.EndWhen!);
                    Unit(new(129, 94), plan.Goals.First(g => g.Side != plan.EndWhen).Side);
                    break;
                case BattleKind.Elimination:
                    foreach (int dx in new[] { -1, 1 })
                    foreach (int dy in new[] { -1, 1 })
                    {
                        var corner = c + new Vector2(dx * 66, dy * 65);
                        art.DrawPolyline([corner - new Vector2(dx * 29, 0), corner, corner - new Vector2(0, dy * 29)], Red, 5, true);
                    }
                    break;
                case BattleKind.Endurance:
                    Vector2[] shield = [new(98, 36), new(165, 64), new(165, 115), new(155, 145),
                        new(132, 171), new(98, 193), new(64, 171), new(41, 145), new(31, 115), new(31, 64)];
                    art.DrawColoredPolygon(shield, A.Deep);
                    art.DrawPolyline([.. shield, shield[0]], A.White, 5, true);
                    var clock = c + Vector2.Up * 7;
                    art.DrawCircle(clock, 42, A.Gold, false, 5, true);
                    art.DrawPolyline([clock + Vector2.Up * 31, clock, clock + new Vector2(21, 13)], A.White, 5, true);
                    for (int i = 0; i < 4; i++)
                        art.DrawCircle(clock + Vector2.Right.Rotated(i * Mathf.Pi / 2) * 34, 2, A.Gold);
                    break;
                case BattleKind.Flag:
                    art.DrawDashedLine(new(40, 183), new(84, 141), TeamSymbols.Color(plan.EndWhen, knownSides), 4, 9);
                    TeamSymbols.Draw(art, new(40, 183), 16, TeamPresentation.For(plan.EndWhen, knownSides).Marker,
                        TeamSymbols.Color(plan.EndWhen, knownSides));
                    art.DrawCircle(new(40, 183), 12, A.White, true, -1, true);
                    art.DrawLine(new(84, 145), new(84, 43), Ink, 6, true);
                    Vector2[] cloth = [new(86, 50), new(111, 44), new(146, 54), new(173, 49),
                        new(173, 101), new(146, 106), new(111, 96), new(86, 102)];
                    art.DrawColoredPolygon(cloth, A.Gold);
                    art.DrawPolyline([.. cloth, cloth[0]], A.White, 3, true);
                    art.DrawCircle(new(84, 43), 7, Ink, true, -1, true);
                    art.DrawCircle(new(84, 43), 5, A.Gold, true, -1, true);
                    break;
            }
        };
        return art;

        void Unit(Vector2 center, string side)
        {
            var identity = TeamPresentation.For(side, knownSides).Marker;
            TeamSymbols.Draw(art, center, 23, identity, A.White);
            TeamSymbols.Draw(art, center, 20, identity, TeamSymbols.Color(side, knownSides));
        }
    }
}
