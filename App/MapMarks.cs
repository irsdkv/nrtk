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
        }
        // Draw the selection last, including when several vehicles share a map point.
        foreach (var machine in machines.OrderBy(m => m.Vehicle == Selected.Vehicle))
        {
            int index = Array.FindIndex(roster, row => row.Vehicle == machine.Vehicle);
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

    private void DrawPublications()
    {
        if (view == null && roster.Length == 0) return;
        var active = view == null ? episode.Publications(Selected.Side) : view.Marks.Select(m => m.Mark);
        foreach (var mark in active)
        {
            var color = Stale(mark.ObservedUs) ? Muted : new Color("5a4485");
            Region(mark.Position, mark.ErrorM, new Color(color, .22f));
            if (!episode.Terrain.Contains(mark.Position)) continue;
            var p = Pixel(mark.Position);
            labels.Add(new Rect2(p - Vector2.One * 10, Vector2.One * 20));
            DrawColoredPolygon([p + new Vector2(0,-9), p + new Vector2(9,0),
                p + new Vector2(0,9), p + new Vector2(-9,0)], color);
            Caption(p, $"{mark.Id} · в. {mark.Version} · {Age(mark.ObservedUs)}", color);
        }
    }

    private void DrawEstimates(ActorView recipient)
    {
        // Retained estimates may predate the latest portion of a sensor stream.
        var observations = recipient.Observations.Concat(recipient.Streams.SelectMany(s => s.Slice.Observations));
        var areas = observations.Select(o => o.Area).Append(recipient.Contact)
            .Concat(recipient.Streams.Select(s => s.LastContact))
            .Concat(recipient.Inbox.Select(m => m.Forwarded)).OfType<Contact>();
        foreach (var contact in areas.Distinct())
        {
            bool old = Stale(contact.SampleUs);
            var tint = old ? Muted : Bronze;
            Region(contact.Estimate, contact.ErrorM, new Color(tint, .27f));
            if (!episode.Terrain.Contains(contact.Estimate)) continue;
            var center = Pixel(contact.Estimate);
            labels.Add(new Rect2(center - Vector2.One * 11, Vector2.One * 22));
            DrawCircle(center, 2, tint);
            Ring(center, 10, tint, old);
            string type = observations.FirstOrDefault(o => o.Area == contact && o.Type != null)?.Type ?? "Оценка";
            Caption(center, $"{type} · {Age(contact.SampleUs)}{HeightText(contact.AltitudeM)}", tint);
        }

        var unanchored = new List<Observation>();
        foreach (int index in Enumerable.Range(0, roster.Length).OrderBy(i => i == selected))
        {
            var row = roster[index];
            var reports = recipient.Streams.Where(s => s.Slice.Source == row.Vehicle)
                .SelectMany(s => s.Slice.Observations);
            if (row.Vehicle == recipient.Assignment!.Vehicle) reports = reports.Concat(recipient.Observations);
            var bearings = reports.Where(o => o.Sector != null);
            // A bearing has an origin only when its source reported a position for the same instant.
            long? time = row.Sample == null ? null : PositionTime(row.Sample);
            bool visible = row.Position is { } p && episode.Terrain.Contains(p);
            unanchored.AddRange(bearings.Where(o => !visible || o.SampleUs != time));
            if (row.Sample is not { } sample || time == null) continue;
            bool stale = !sample.NavigationAvailable || Stale(time.Value);
            Region(sample.Pose.Position, sample.ErrorM, new Color(stale ? Muted : Team(index), .25f));
            if (!visible) continue;
            foreach (int sector in bearings.Where(o => o.SampleUs == time).Select(o => o.Sector!.Value).Distinct())
            {
                var at = Pixel(sample.Pose.Position);
                float angle = sector * Mathf.Tau / 8;
                for (int i = -1; i <= 1; i++)
                {
                    var end = at + Vector2.FromAngle(angle + i * Mathf.Tau / 16) * 48;
                    DrawLine(at, end, stale ? Muted : Bronze, i == 0 ? 2 : 1, true);
                }
            }
            MarkMachine(index, sample.Pose, sample.AltitudeM, sample.Flight,
                PayloadState(sample.HasPayload, sample.Payload, sample.Charges).Marker, stale);
        }
        if (unanchored.Count == 0) return;
        const string arrows = "→↘↓↙←↖↑↗";
        var directions = unanchored.Select(o => o.Sector!.Value).Distinct().Order()
            .Select(i => $"{arrows[i]} {Directions[i]}");
        long first = unanchored.Min(o => o.SampleUs), last = unanchored.Max(o => o.SampleUs);
        string age = first == last ? Age(first) : $"{Age(last)} – {Age(first)}";
        Text(300, 90, $"Секторы без точки наблюдения   ·   {age} назад", 13, Muted);
        Text(300, 106, string.Join("  ", directions), 15, Stale(last) ? Muted : Bronze, true);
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
        if (showTask && (roster[index].Guidance ?? roster[index].Destination) is { } destination &&
            episode.Terrain.Contains(destination) && (actual == null || selected == index))
        {
            var target = Pixel(destination);
            if (point.DistanceTo(target) > 26)
            {
                DrawDashedLine(point.MoveToward(target, 20), target, tint, 2, 6);
            }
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
        string suffix = stale && roster[index].Sample is { } sample && PositionTime(sample) is { } time
            ? $" · архив · {Age(time)}" : flight == null ? status : HeightText(z);
        Caption(point, roster[index].Vehicle + suffix, tint);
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
