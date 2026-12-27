using Godot;

namespace Nrtk;

public partial class Battle
{
    private readonly List<Rect2> labels = [];
    private readonly Dictionary<string, string> stationSigns = [];

    // Only the researcher sees the installed type. A disabled drive alone is
    // insufficient evidence that the assembly is a stationary device.
    private string StationSign(Machine machine)
    {
        if (machine.Drive || machine.Flight != null) return "";
        if (stationSigns.TryGetValue(machine.Vehicle, out var sign)) return sign;
        var build = episode.Inspect(machine.Vehicle).Build;
        if (build.Design.Owner(FunctionKind.Drive) != null) sign = "";
        else if (build.Design.Owner(FunctionKind.Payload) != null && build.Effect.Impact.Zone?.Light > 0) sign = "СВ";
        else if (build.Design.Owner(FunctionKind.Camera) == null) sign = "СТ";
        else if (build.Sensors.Any(s => s.Channel == SensorChannel.Sound)) sign = "ЗВ";
        else sign = build.Sensors.Any(s => s.Channel == SensorChannel.Visual) ? "К" : "СТ";
        return stationSigns[machine.Vehicle] = sign;
    }

    private void DrawWorld(IReadOnlyList<Machine> machines)
    {
        foreach (var site in episode.Fields.ActiveSites)
        {
            var at = Pixel(site.Body.Center);
            Color tint = site.Hazard == null ? Ink : Red;
            Region(site.Body.Center, site.Body.Radius, new Color(tint, .55f));
            DrawLine(at - new Vector2(5, 5), at + new Vector2(5, 5), tint, 2, true);
            DrawLine(at - new Vector2(-5, 5), at + new Vector2(-5, 5), tint, 2, true);
        }
        foreach (var zone in episode.Fields.Zones)
        {
            bool lit = zone.Profile.Light > 0;
            Region(zone.Center, zone.RadiusM, new Color(lit ? "ffcb485e" : "66738170"));
            Caption(Pixel(zone.Center), $"{(lit ? "Свет" : "Завеса")} · {(zone.UntilUs - episode.NowUs) / 1e6:0.0} с", lit ? Bronze : Muted);
        }

        foreach (var machine in machines)
        {
            foreach (var body in episode.Loose(machine.Vehicle))
                DrawCircle(Pixel(body.Center), (float)body.Radius * ScaleM, Ink);
            labels.Add(new Rect2(Pixel(machine.Pose.Position) - Vector2.One * 16, Vector2.One * 32));
        }
        // Draw the selection last, including when several vehicles share a map point.
        foreach (var machine in machines.OrderBy(m => m.Vehicle == Selected.Vehicle))
        {
            int index = Array.FindIndex(Actors, a => a.Vehicle == machine.Vehicle);
            if (contours)
            {
                foreach (var body in episode.Footprint(machine.Vehicle))
                {
                    Vector2 p = Pixel(body.Center);
                    float radius = (float)body.Radius * ScaleM;
                    DrawCircle(p, radius, new Color(Team(index), .23f), true, -1, true);
                    DrawCircle(p, radius, Team(index), false, 1, true);
                }
            }
            string status = PayloadState(machine.HasPayload, machine.Payload, machine.Charges, machine.Durability).Marker;
            bool close = machines.Any(other => other.Vehicle != machine.Vehicle &&
                other.Pose.Position.DistanceTo(machine.Pose.Position) * ScaleM < 32);
            MarkMachine(index, machine.Pose, machine.Z, machine.Flight, status, false, machine, close);
        }
    }

    private static long? PositionTime(Telemetry self) =>
        self.NavigationUs ?? (self.NavigationAvailable ? self.SampleUs : null);

    private void DrawEstimates(ActorView view)
    {
        // A retained contact can predate the newest set of detector reports.
        var areas = view.Observations.Select(o => o.Area).Append(view.Contact).OfType<Contact>();
        foreach (var contact in areas.Distinct())
        {
            bool old = Stale(contact.SampleUs);
            var tint = old ? Muted : Bronze;
            Region(contact.Estimate, contact.ErrorM, new Color(tint, .27f));
            if (!episode.Terrain.Contains(contact.Estimate)) continue;
            var center = Pixel(contact.Estimate);
            DrawCircle(center, 2, tint);
            Ring(center, 10, tint, old);
            if (contact == view.Contact)
                Caption(center, (old ? "Отметка · архив" : "Отметка") + HeightText(contact.AltitudeM), tint);
        }
        if (view.Self is not { } self || PositionTime(self) is not { } time) return;
        bool stale = !self.NavigationAvailable || Stale(time);
        Region(self.Pose.Position, self.ErrorM, new Color(stale ? Muted : Team(selected), .25f));
        if (!episode.Terrain.Contains(self.Pose.Position)) return;
        if (self.NavigationAvailable)
            foreach (int sector in view.Observations.Where(o => o.SampleUs == time && o.Sector != null)
                         .Select(o => o.Sector!.Value).Distinct())
            {
                var at = Pixel(self.Pose.Position);
                float angle = sector * Mathf.Tau / 8;
                for (int i = -1; i <= 1; i++)
                {
                    var end = at + Vector2.FromAngle(angle + i * Mathf.Tau / 16) * 48;
                    DrawLine(at, end, stale ? Muted : Bronze, i == 0 ? 2 : 1, true);
                }
            }
        MarkMachine(selected, self.Pose, self.AltitudeM, self.Flight,
            PayloadState(self.HasPayload, self.Payload, self.Charges).Marker, stale);
    }

    // Clip disks at the map edge. A sensor estimate can lie far outside the map.
    private void Region(Point center, double radius, Color color)
    {
        var terrain = episode.Terrain;
        if (radius <= 0) return;
        if (center.X >= radius && center.Y >= radius &&
            center.X + radius <= terrain.Width && center.Y + radius <= terrain.Height)
        {
            DrawCircle(Pixel(center), (float)radius * ScaleM, color, true, -1, true);
            return;
        }
        for (int y = 0; y < MapSize; y++)
        {
            double offset = ((y + .5) / ScaleM - center.Y) / radius;
            if (Math.Abs(offset) >= 1) continue;
            double span = radius * Math.Sqrt(1 - offset * offset);
            double left = Math.Max(0, center.X - span), right = Math.Min(terrain.Width, center.X + span);
            if (right > left) DrawLine(Origin + new Vector2((float)left * ScaleM, y + .5f),
                Origin + new Vector2((float)right * ScaleM, y + .5f), color, 1);
        }
    }

    private void Ring(Vector2 p, float radius, Color tint, bool old)
    {
        if (!old) DrawArc(p, radius, 0, Mathf.Tau, 40, tint, 1.5f, true);
        else
            for (int i = 0; i < 12; i++)
                DrawArc(p, radius, i * Mathf.Tau / 12, (i + .6f) * Mathf.Tau / 12, 4, tint, 2, true);
    }

    private static string HeightText(double? z) => z is { } h ? $" · Z {Measure(h)} м" : "";

    private void MarkMachine(int index, Pose pose, double? z, FlightStatus? flight, string status,
        bool stale, Machine? actual = null, bool close = false)
    {
        var point = Pixel(pose.Position);
        Color tint = stale ? Muted : Team(index);
        var target = Pixel(Actors[index].Destination);
        if (selected == index && showTask && point.DistanceTo(target) > 26)
        {
            DrawDashedLine(point.MoveToward(target, 20), target, tint, 2, 6);
            DrawCircle(target, 5, tint, false, 2, true);
        }
        if (selected == index) Ring(point, close ? 14 : 21, tint, stale);
        if (actual == null || !contours)
        {
            Color skin = actual == null ? Colors.White : Color.FromString(actual.Skin, Colors.White);
            string station = actual == null ? "" : StationSign(actual);
            var size = Vector2.One * (close ? .67f : 1);
            DrawSetTransform(point, (float)pose.Heading, size);
            DrawCircle(Vector2.Zero, 16, Colors.White, true, -1, true);
            if (FirstSide(index)) DrawCircle(Vector2.Zero, 15, tint, true, -1, true);
            else DrawColoredPolygon([new(-15,0), new(-9,-13), new(9,-13), new(15,0), new(9,13), new(-9,13)], tint);
            DrawColoredPolygon([new(16,-5), new(23,0), new(16,5)], tint);
            if (station.Length > 0)
            {
                DrawSetTransform(point, 0, size);
                DrawLine(new(-6,8), new(6,8), skin, 2);
                DrawString(bold, new(-13, 5), station, HorizontalAlignment.Center, 26, 12, Colors.White);
            }
            else if (flight == null)
            {
                DrawRect(new Rect2(-8,-8,16,3), Colors.White);
                DrawRect(new Rect2(-8,5,16,3), Colors.White);
                DrawRect(new Rect2(-7,-3,12,6), skin);
                DrawLine(Vector2.Zero, new(11,0), Colors.White, 2);
            }
            else if (actual?.Wing ?? flight.Mode == AirMode.Wing)
            {
                DrawColoredPolygon([new(-7,-11), new(11,0), new(-7,11), new(-3,0)], Colors.White);
                DrawLine(new(-3,0), new(5,0), skin, 3);
            }
            else
            {
                foreach (var rotor in new Vector2[] { new(-6,-6), new(-6,6), new(6,6), new(6,-6) })
                {
                    DrawLine(Vector2.Zero, rotor, Colors.White, 2);
                    DrawCircle(rotor, 3, Colors.White, true, -1, true);
                }
                DrawCircle(Vector2.Zero, 3, skin);
            }
            DrawSetTransform(Vector2.Zero);
        }
        string suffix = stale ? " · архив" : flight == null ? status : HeightText(z);
        Caption(point, Actors[index].Vehicle + suffix, tint);
    }

    private void Caption(Vector2 point, string text, Color background)
    {
        float width = Math.Min(240, bold.GetStringSize(text, fontSize: 13).X + 14);
        var box = new Rect2(Math.Clamp(point.X - width / 2, 5, 679 - width), point.Y - 46, width, 21);
        // Stagger labels for nearby starts and mounted aircraft without moving the icons.
        for (int i = 0; i < 12; i++)
        {
            box.Position = new(box.Position.X, point.Y + (i % 2 == 0 ? -46 - i / 2 * 24 : 25 + i / 2 * 24));
            if (box.Position.Y >= Origin.Y && box.End.Y <= Origin.Y + MapSize &&
                !labels.Any(rect => rect.Intersects(box))) break;
        }
        if (box.Position.Y < Origin.Y || box.End.Y > Origin.Y + MapSize || labels.Any(r => r.Intersects(box))) return;
        labels.Add(box);
        if (Math.Abs(box.GetCenter().Y - point.Y) > 42)
        {
            var edge = new Vector2(box.GetCenter().X, point.Y < box.Position.Y ? box.Position.Y : box.End.Y);
            DrawLine(point.MoveToward(edge, 17), edge, background, 1, true);
        }
        DrawRect(box, background);
        DrawString(bold, box.Position + new Vector2(7, 15), text, width: width - 10, fontSize: 13, modulate: Colors.White);
    }
}
