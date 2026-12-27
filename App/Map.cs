using Godot;

namespace Nrtk;

public partial class Battle
{
    private const int MapSize = 640;
    private static readonly Vector2 Origin = new(22, 98);
    private static readonly Color Bronze = new("8d601a");
    private ImageTexture relief = null!;
    private bool showGrid = true;
    private float ScaleM => MapSize / (float)episode.Terrain.Width;
    private Vector2 Pixel(Point p) => Origin + new Vector2((float)p.X, (float)p.Y) * ScaleM;

    private void DrawMap(ActorView? view)
    {
        var ground = episode.Terrain;
        DrawRect(new Rect2(0, 76, 684, 684), new Color("e5dfca"));
        DrawTexture(relief, Origin);
        DrawRect(new Rect2(Origin, new Vector2(MapSize, MapSize)), new Color("898571"), false);
        if (showGrid)
        {
            for (int m = 20; m < ground.Width; m += 20)
            {
                var grid = new Color("4b5c5340");
                DrawLine(Pixel(new(m, 0)), Pixel(new(m, ground.Height)), grid);
                DrawLine(Pixel(new(0, m)), Pixel(new(ground.Width, m)), grid);
                Text(Origin.X + m * ScaleM - 10, 92, $"{m}", 12, Ink);
                Text(1, Origin.Y + m * ScaleM + 4, $"{m}", 11, Ink);
            }
            Text(5, 92, "м", 12, Ink);
        }

        foreach (var rock in ground.Obstacles)
        {
            var center = Pixel(rock.Center);
            float radius = (float)rock.Radius * ScaleM;
            DrawCircle(center, radius, new Color("62665a"), true, -1, true);
            DrawCircle(center - Vector2.One * radius * 0.08f, radius * 0.83f, new Color("94917a"));
            DrawArc(center, radius * 0.78f, 3.4f, 5.3f, 16, new Color("c4bfa7"), 2, true);
            for (int i = -1; i <= 1; i++)
            {
                Vector2 offset = Vector2.One * radius * (i * 0.28f);
                Vector2 stroke = new Vector2(1, -1) * radius * (0.39f - Math.Abs(i) * 0.12f);
                DrawLine(center + offset - stroke, center + offset + stroke, new Color("5b6254"), 1, true);
            }
        }
        // Label the 5 m contour where each ridge meets the valley.
        foreach (int x in new[] { 22, 121 })
        foreach (int direction in new[] { -1, 1 })
        {
            for (int y = 80; y is > 0 and < 160; y += direction)
            {
                if (ground.HeightAt(new(x, y)) < 5) continue;
                var at = Pixel(new(x, y));
                DrawCircle(at, 8, new Color("e9e3ca"));
                Text(at.X - 4, at.Y + 4, "5", 12, Bronze, true);
                break;
            }
        }
        foreach (int x in new[] { 24, 110 })
        foreach (int y in new[] { 26, 130 })
        {
            Point spot = new(x, y);
            Vector2 marker = Pixel(spot);
            DrawCircle(marker, 2, Ink);
            Text(marker.X + 5, marker.Y + 5, $"{ground.HeightAt(spot):0.0}", 13, Ink, true);
        }

        var visibleGoals = episode.Scenario.Goals.Where(g => view == null || g.Side == Selected.Side);
        foreach (var goal in visibleGoals.DistinctBy(g => (g.Center, g.RadiusM)))
        {
            var p = Pixel(goal.Center);
            float r = (float)goal.RadiusM * ScaleM;
            DrawCircle(p, r, new Color("e3ae3124"));
            for (int n = 0; n < 48; n++)
                DrawArc(p, r, n * Mathf.Tau / 48, (n + 0.6f) * Mathf.Tau / 48, 4, Bronze, 1.8f, true);
            Caption(p + Vector2.Up * (r + 1), "Зона цели", Bronze);
        }

        if (view == null)
        {
            foreach (var machine in episode.Machines)
            {
                int index = Array.FindIndex(Actors, a => a.Vehicle == machine.Vehicle);
                DrawMachine(index, machine.Pose,
                    PayloadState(machine.HasPayload, machine.Payload, machine.Charges, machine.Durability).Marker, false);
            }
        }
        else
        {
            if (view.Self is { } self)
                DrawMachine(selected, self.Pose, PayloadState(self.HasPayload, self.Payload, self.Charges).Marker, Stale(self.SampleUs));
            if (view.Contact is { } contact && ground.Contains(contact.Estimate))
            {
                var center = Pixel(contact.Estimate);
                bool old = Stale(contact.SampleUs);
                var tint = old ? Muted : Bronze;
                // Keep the true error on the card when its disk would extend past the map.
                var at = contact.Estimate;
                if (contact.ErrorM > 0 && contact.ErrorM <= Math.Min(Math.Min(at.X, ground.Width - at.X),
                    Math.Min(at.Y, ground.Height - at.Y)))
                    DrawCircle(center, (float)contact.ErrorM * ScaleM, tint);
                DrawArc(center, 13, 0, Mathf.Tau, 32, tint, 2, true);
                Caption(center + Vector2.Down * 34, old ? "Старая отметка" : "Отметка", tint);
            }
        }

        var north = new Vector2(625, 149);
        DrawCircle(north, 24, new Color("fffbeecc"));
        DrawColoredPolygon([north + Vector2.Up * 17, north + new Vector2(-8, 11), north, north + new Vector2(8, 11)], Ink);
        Text(620, 123, "С", 14, Ink, true);
        DrawRect(new Rect2(38, 684, 608, 40), new Color("fffbeef2"));
        DrawRect(new Rect2(52, 700, 20 * ScaleM, 5), Ink);
        DrawRect(new Rect2(52 + 10 * ScaleM, 701, 10 * ScaleM - 1, 3), Colors.White);
        Text(139, 709, "20 м", 13, Ink, true);
        Text(194, 709, "Горизонтали 1 м", 13, Ink);
        DrawCircle(new(342, 704), 6, new Color("696957"));
        Text(355, 709, "Преграда", 13, Ink);
        DrawRect(new Rect2(448, 696, 16, 16), new Color("dbc698"));
        for (int i = 0; i < 3; i++)
            DrawLine(new(450 + 4 * i, 710), new(454 + 4 * i, 698), Bronze, 1, true);
        Text(471, 709, "Тяжёлый грунт", 13, Ink);
    }

    private void DrawMachine(int index, Pose pose, string payload, bool old)
    {
        Color tint = old ? Muted : Team(index);
        var target = Pixel(Actors[index].Destination);
        // The destination is on the map by construction. A delivered estimate need not be.
        if (!episode.Terrain.Contains(pose.Position) || !float.IsFinite((float)pose.Heading))
        {
            DrawCircle(target, 5, tint, false, 2, true);
            return;
        }
        var point = Pixel(pose.Position);
        float distance = point.DistanceTo(target);
        if (distance > 34)
        {
            for (int d = 0; d < distance - 6; d += 12)
                DrawLine(point.MoveToward(target, d), point.MoveToward(target, d + 6), tint, 2, true);
            DrawCircle(target, 5, tint, false, 2, true);
        }
        if (selected == index)
        {
            DrawCircle(point, 31, new Color(tint, 0.12f));
            DrawArc(point, 30, 0, Mathf.Tau, 64, tint, 1.6f, true);
        }
        DrawSetTransform(point, (float)pose.Heading);
        DrawCircle(Vector2.Zero, 21, Colors.White, true, -1, true);
        if (FirstSide(index))
            DrawCircle(Vector2.Zero, 19, tint, true, -1, true);
        else
            DrawColoredPolygon([new(-19,0), new(-12,-17), new(12,-17), new(19,0), new(12,17), new(-12,17)], tint);
        DrawColoredPolygon([new(20,-6), new(29,0), new(20,6)], tint);
        DrawRect(new Rect2(-10,-10,20,4), Colors.White);
        DrawRect(new Rect2(-10,6,20,4), Colors.White);
        DrawRect(new Rect2(-8,-4,14,8), Colors.White);
        DrawLine(Vector2.Zero, new(14,0), Colors.White, 3);
        DrawSetTransform(Vector2.Zero);
        string state = old ? " · архив" : payload;
        Caption(point + Vector2.Up * 48, Actors[index].Vehicle + state, tint);
    }

    private void Caption(Vector2 center, string value, Color background)
    {
        float w = bold.GetStringSize(value, fontSize: 14).X + 20;
        DrawRect(new Rect2(center.X - w / 2, center.Y - 12, w, 24), background);
        Text(center.X - w / 2 + 10, center.Y + 5, value, 14, Colors.White, true);
    }
}
