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
            var at = MapPoint(site.Body.Center);
            Color tint = site.Hazard == null ? Ink : Red;
            Region(site.Body.Center, site.Body.Radius, new Color(tint, .55f));
            mapCanvas.DrawLine(at - new Vector2(5, 5), at + new Vector2(5, 5), tint, 2, true);
            mapCanvas.DrawLine(at - new Vector2(-5, 5), at + new Vector2(-5, 5), tint, 2, true);
        }
        foreach (var zone in episode.Fields.Zones)
        {
            bool lit = zone.Profile.Light > 0;
            Region(zone.Center, zone.RadiusM, new Color(lit ? "ffcb485e" : "66738170"));
            Caption(MapPoint(zone.Center), $"{(lit ? "Свет" : "Завеса")} · {(zone.UntilUs - episode.NowUs) / 1e6:0.0} с", lit ? Bronze : Muted);
        }

        foreach (var machine in machines)
        {
            foreach (var part in episode.Detached(machine.Vehicle))
            {
                Vector2 at = MapPoint(part.Body.Center);
                float radius = (float)part.Body.Radius * ScaleM;
                if (contours)
                {
                    mapCanvas.DrawCircle(at, radius, Ink, false, 1, true);
                    continue;
                }
                var square = new Rect2(at - Vector2.One * 9, Vector2.One * 18);
                mapCanvas.DrawRect(square, Ink);
                mapCanvas.DrawRect(square.Grow(-2), Color.FromString(part.Skin, Ink));
                if (part.Kind == PartKind.Generator)
                    mapCanvas.DrawPolyline([at + new Vector2(2,-6), at + new Vector2(-3,0),
                        at + new Vector2(3,0), at + new Vector2(-2,6)], Colors.White, 2, true);
                else mapCanvas.DrawCircle(at, 3, Colors.White);
                Caption(at, $"{part.Name} · {machine.Vehicle} · {part.Id}", Ink);
            }
        }
        // Draw the selection last, including when several vehicles share a map point.
        foreach (var machine in machines.OrderBy(m => m.Vehicle == Selected.Vehicle))
        {
            int index = Array.FindIndex(roster, row => row.Vehicle == machine.Vehicle);
            if (contours)
            {
                foreach (var body in episode.Footprint(machine.Vehicle))
                {
                    Vector2 p = MapPoint(body.Center);
                    float radius = (float)body.Radius * ScaleM;
                    mapCanvas.DrawCircle(p, radius, new Color(Team(index), .23f), true, -1, true);
                    mapCanvas.DrawCircle(p, radius, Team(index), false, 1, true);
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
            bool old = Stale(mark.ObservedUs);
            var color = old ? Muted : new Color("5a4485");
            Region(mark.Position, mark.ErrorM, new Color(color, .22f));
            if (!episode.Terrain.Contains(mark.Position)) continue;
            var p = MapPoint(mark.Position);
            mapCanvas.DrawColoredPolygon([p + new Vector2(0,-9), p + new Vector2(9,0),
                p + new Vector2(0,9), p + new Vector2(-9,0)], color);
            Caption(p, $"{mark.Id} · в. {mark.Version} · {(old ? "архив · " : "")}{Age(mark.ObservedUs)}", color);
        }
    }

    private void DrawEstimates(ActorView recipient)
    {
        // Retained estimates may predate the latest portion of a sensor stream.
        var observations = recipient.Streams.SelectMany(s => s.Slice.Observations);
        var areas = observations.Select(o => o.Area)
            .Concat(recipient.Streams.Select(s => s.LastContact))
            .Concat(recipient.Inbox.Select(m => m.Forwarded)).OfType<Contact>();
        foreach (var contact in areas.Distinct())
        {
            bool old = Stale(contact.SampleUs);
            var tint = old ? Muted : Bronze;
            Region(contact.Estimate, contact.ErrorM, new Color(tint, .27f));
            if (!episode.Terrain.Contains(contact.Estimate)) continue;
            var center = MapPoint(contact.Estimate);
            mapCanvas.DrawCircle(center, 2, tint);
            Ring(center, 10, tint, old);
            string type = observations.FirstOrDefault(o => o.Area == contact && o.Type != null)?.Type
                ?? (contact.Environmental ? "Среда" : "Оценка");
            Caption(center, $"{type} · {(old ? "архив · " : "")}{Age(contact.SampleUs)}{HeightText(contact.AltitudeM)}", tint);
        }

        var unanchored = new List<Observation>();
        foreach (int index in Enumerable.Range(0, roster.Length).OrderBy(i => i == selected))
        {
            var row = roster[index];
            var reports = recipient.Streams.Where(s => s.Slice.Source == row.Vehicle)
                .SelectMany(s => s.Slice.Observations);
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
                var at = MapPoint(sample.Pose.Position);
                float angle = sector * Mathf.Tau / 8;
                for (int i = -1; i <= 1; i++)
                {
                    var end = at + Vector2.FromAngle(angle + i * Mathf.Tau / 16) * 48;
                    mapCanvas.DrawLine(at, end, stale ? Muted : Bronze, i == 0 ? 2 : 1, true);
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
        MapNote($"Секторы без точки · {(Stale(last) ? "архив · " : "")}{age} назад   {string.Join("  ", directions)}");
    }

    // Clip disks at the map edge. A sensor estimate can lie far outside the map.
    private void Region(Point center, double radius, Color color)
    {
        if (radius <= 0) return;
        // The canvas clips ordinary disks. Keep very large or distant estimates
        // in double precision until they intersect the visible rectangle.
        if (episode.Terrain.Contains(center) && radius * ScaleM <= MapSize * 2)
        {
            mapCanvas.DrawCircle(MapPoint(center), (float)radius * ScaleM, color, true, -1, true);
            return;
        }
        for (int y = 0; y < MapSize; y++)
        {
            double dy = ((y + .5 + offset.Y) / ScaleM - center.Y) / radius;
            if (Math.Abs(dy) >= 1) continue;
            double span = radius * Math.Sqrt(1 - dy * dy);
            double left = Math.Max(0, (center.X - span) * ScaleM - offset.X);
            double right = Math.Min(MapSize, (center.X + span) * ScaleM - offset.X);
            if (right > left) mapCanvas.DrawLine(new((float)left, y + .5f), new((float)right, y + .5f), color, 1);
        }
    }

    private void Ring(Vector2 p, float radius, Color tint, bool old)
    {
        if (!old) mapCanvas.DrawArc(p, radius, 0, Mathf.Tau, 40, tint, 1.5f, true);
        else
            for (int i = 0; i < 12; i++)
                mapCanvas.DrawArc(p, radius, i * Mathf.Tau / 12, (i + .6f) * Mathf.Tau / 12, 4, tint, 2, true);
    }

    private static string HeightText(double? z) => z is { } h ? $" · Z {Measure(h)} м" : "";

    private void MarkMachine(int index, Pose pose, double? z, FlightStatus? flight, string status,
        bool stale, Machine? actual = null, bool close = false)
    {
        var point = MapPoint(pose.Position);
        Color tint = stale ? Muted : Team(index);
        if (showTask && (roster[index].Guidance ?? roster[index].Destination) is { } destination &&
            episode.Terrain.Contains(destination) && (actual == null || selected == index))
        {
            var target = MapPoint(destination);
            if (point.DistanceTo(target) > 26)
            {
                mapCanvas.DrawDashedLine(point.MoveToward(target, 20), target, tint, 2, 6);
            }
        }
        if (selected == index || stale) Ring(point, close ? 14 : 21, tint, stale);
        if (actual == null || !contours)
        {
            Color skin = actual == null ? Colors.White : Color.FromString(actual.Skin, Colors.White);
            string station = actual != null ? StationSign(actual) :
                roster[index].Sample is { Flight: null, Ground: null } ? "СТ" : "";
            var size = Vector2.One * (close ? .67f : 1);
            mapCanvas.DrawSetTransform(point, (float)pose.Heading, size);
            mapCanvas.DrawCircle(Vector2.Zero, 16, Colors.White, true, -1, true);
            if (FirstSide(index)) mapCanvas.DrawCircle(Vector2.Zero, 15, tint, true, -1, true);
            else mapCanvas.DrawColoredPolygon([new(-15,0), new(-9,-13), new(9,-13), new(15,0), new(9,13), new(-9,13)], tint);
            mapCanvas.DrawColoredPolygon([new(16,-5), new(23,0), new(16,5)], tint);
            if (station.Length > 0)
            {
                mapCanvas.DrawSetTransform(point, 0, size);
                mapCanvas.DrawLine(new(-6,8), new(6,8), skin, 2);
                mapCanvas.DrawString(bold, new(-13, 5), station, HorizontalAlignment.Center, 26, 12, Colors.White);
            }
            else if (flight == null)
            {
                mapCanvas.DrawRect(new Rect2(-8,-8,16,3), Colors.White);
                mapCanvas.DrawRect(new Rect2(-8,5,16,3), Colors.White);
                mapCanvas.DrawRect(new Rect2(-7,-3,12,6), skin);
                mapCanvas.DrawLine(Vector2.Zero, new(11,0), Colors.White, 2);
            }
            else if (actual?.Wing ?? flight.Mode == AirMode.Wing)
            {
                mapCanvas.DrawColoredPolygon([new(-7,-11), new(11,0), new(-7,11), new(-3,0)], Colors.White);
                mapCanvas.DrawLine(new(-3,0), new(5,0), skin, 3);
            }
            else
            {
                foreach (var rotor in new Vector2[] { new(-6,-6), new(-6,6), new(6,6), new(6,-6) })
                {
                    mapCanvas.DrawLine(Vector2.Zero, rotor, Colors.White, 2);
                    mapCanvas.DrawCircle(rotor, 3, Colors.White, true, -1, true);
                }
                mapCanvas.DrawCircle(Vector2.Zero, 3, skin);
            }
            mapCanvas.DrawSetTransform(Vector2.Zero);
        }
        string suffix = stale && roster[index].Sample is { } sample && PositionTime(sample) is { } time
            ? $" · архив · {Age(time)}" : flight == null ? status : HeightText(z);
        if (!stale && (actual?.Ground ?? roster[index].Sample?.Ground) == GroundOrder.Off)
            suffix = " · привод выключен" + suffix;
        Caption(point, roster[index].Vehicle + suffix, tint, selected == index ? 3 : 1);
    }

    // Place captions after all visible symbols. The selected vehicle and objective
    // get first choice; coincident vehicles keep their actual positions.
    private readonly List<(Vector2 At, string Text, Color Color, int Priority)> captions = [];

    private void Caption(Vector2 point, string text, Color color, int priority = 0)
    {
        if (!MapBounds.Grow(1).HasPoint(point)) return;
        labels.Add(new Rect2(point - Vector2.One * 10, Vector2.One * 20));
        captions.Add((point, text, color, priority));
    }

    private void DrawCaptions()
    {
        foreach (var (at, text, color, priority) in captions.OrderByDescending(c => c.Priority))
        {
            int fontSize = priority > 0 ? 14 : 13;
            var font = AtlasUi.Bold;
            float width = Math.Clamp(font.GetStringSize(text, fontSize: fontSize).X + 18, 68, 260);
            float x = Math.Clamp(at.X - width / 2, 34, MapSize - width - 4);
            for (int i = 0; i < 16; i++)
            {
                bool below = (i % 2 == 0) != (priority == 2);
                float dy = 26 + i / 2 * 27;
                var box = new Rect2(x, below ? at.Y + dy : at.Y - dy - 23, width, 23);
                if (!MapBounds.Encloses(box) || labels.Any(r => r.Intersects(box))) continue;
                labels.Add(box.Grow(2));
                var edge = new Vector2(box.GetCenter().X, below ? box.Position.Y : box.End.Y);
                if (at.DistanceTo(edge) > 34 || priority == 0)
                    mapCanvas.DrawLine(at.MoveToward(edge, priority == 0 ? 8 : 17), edge, color, 1, true);
                mapCanvas.DrawRect(box, color);
                mapCanvas.DrawString(font, box.Position + new Vector2(7, 16), text,
                    HorizontalAlignment.Center, width - 14, fontSize, AtlasUi.White);
                break;
            }
        }
    }
}
