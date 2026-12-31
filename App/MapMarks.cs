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

    private IEnumerable<(DetachedPart Part, string Label)> DetachedLabels()
    {
        foreach (var machine in episode.Scenario.Vehicles)
        foreach (var group in episode.Detached(machine.Vehicle).GroupBy(part => part.Name))
        {
            int number = 0;
            bool multiple = group.Count() > 1;
            foreach (var part in group)
            {
                string name = multiple ? $"{part.Name} №{++number}" : part.Name;
                yield return (part, $"{name} · {machine.Vehicle}");
            }
        }
    }

    private const int NearbyOnly = -1, ArchivedEstimate = -2;

    private void DrawWorld(IReadOnlyList<Machine> machines)
    {
        // A caption and the adjacent marker need about 90 px. Keep isolated pairs
        // fully labelled, even if they meet. Shrink symbols continuously, never hit areas.
        (float Scale, bool Crowded) Spacing(Point center, string? vehicle = null)
        {
            float scale = 1;
            int neighbors = 0;
            foreach (var other in machines)
            {
                if (other.Vehicle == vehicle) continue;
                float gap = (float)other.Pose.Position.DistanceTo(center) * ScaleM;
                if (gap < 90) neighbors++;
                scale = Math.Min(scale, gap / 38);
            }
            return (Math.Max(.6f, scale), neighbors >= 2);
        }

        foreach (var site in episode.Fields.ActiveSites)
        {
            var at = MapPoint(site.Body.Center);
            Color tint = site.Hazard == null ? Ink : Red;
            Plane.Region(site.Body.Center, site.Body.Radius, new Color(tint, .55f));
            mapCanvas.DrawLine(at - new Vector2(5, 5), at + new Vector2(5, 5), tint, 2, true);
            mapCanvas.DrawLine(at - new Vector2(-5, 5), at + new Vector2(-5, 5), tint, 2, true);
        }
        foreach (var zone in episode.Fields.Zones)
        {
            bool lit = zone.Profile.Light > 0;
            Plane.Region(zone.Center, zone.RadiusM, new Color(lit ? "ffcb485e" : "66738170"));
            Caption(MapPoint(zone.Center), $"{(lit ? "Свет" : "Завеса")} · {(zone.UntilUs - episode.NowUs) / 1e6:0.0} с", lit ? Bronze : Muted);
        }

        foreach (var (part, label) in DetachedLabels())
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
            Caption(at, label, Ink, Spacing(part.Body.Center).Crowded ? NearbyOnly : 0, square.Size.X / 2);
        }
        // Draw the selection last, including when several vehicles share a map point.
        foreach (var machine in machines.OrderBy(m => m.Vehicle == Selected.Vehicle))
        {
            int index = Array.FindIndex(roster, row => row.Vehicle == machine.Vehicle);
            var (scale, crowded) = Spacing(machine.Pose.Position, machine.Vehicle);
            float inset = contours ? 0 : IconRadius * scale;
            if (contours)
            {
                foreach (var body in episode.Footprint(machine.Vehicle))
                {
                    Vector2 p = MapPoint(body.Center);
                    float radius = (float)body.Radius * ScaleM;
                    // Offset parts and trailers do not enlarge the central disk.
                    if (body.Center == machine.Pose.Position) inset = Math.Max(inset, radius);
                    mapCanvas.DrawCircle(p, radius, new Color(Team(index), .23f), true, -1, true);
                    mapCanvas.DrawCircle(p, radius, Team(index), false, 1, true);
                    KeepMapUnitBounds(machine.Vehicle,new Rect2(p-Vector2.One*radius,Vector2.One*radius*2));
                }
            }
            string label = crowded && index != selected ? machine.Vehicle : MachineLabel(roster[index]).Text;
            MarkMachine(index, machine.Pose, machine.Flight, label, false, machine, scale, crowded, inset);
        }
    }

    private static long? PositionTime(Telemetry self) =>
        self.NavigationUs ?? (self.NavigationAvailable ? self.SampleUs : null);

    private static string? ArchivedPosition(ActorView? actor, long time) =>
        actor?.Objective?.Contest?.Kind is BattleKind.Elimination or BattleKind.Endurance
            ? $"позиция в\u00a0{Seconds(time).Replace(' ', '\u00a0')}" : null;

    private void DrawPublications()
    {
        if (view == null && roster.Length == 0) return;
        var active = view == null ? episode.Publications(Selected.Side) : view.Marks.Select(m => m.Mark);
        foreach (var mark in active)
        {
            bool old = Stale(mark.ObservedUs);
            var color = old ? Muted : new Color("5a4485");
            Plane.Region(mark.Position, mark.ErrorM, new Color(color, .22f));
            if (!episode.Terrain.Contains(mark.Position)) continue;
            var p = MapPoint(mark.Position);
            mapCanvas.DrawColoredPolygon([p + new Vector2(0,-9), p + new Vector2(9,0),
                p + new Vector2(0,9), p + new Vector2(-9,0)], color);
            Caption(p, $"{mark.Id} · в. {mark.Version} · {(old ? "архив · " : "")}{Age(mark.ObservedUs)} назад", color);
        }
    }

    private static IEnumerable<(Contact Area, string Type)> KnownEstimates(ActorView recipient)
    {
        // Retained estimates may predate the latest portion of a sensor stream.
        var observations = recipient.Streams.SelectMany(s => s.Slice.Observations);
        var areas = observations.Select(o => o.Area)
            .Concat(recipient.Streams.Select(s => s.LastContact))
            .Concat(recipient.Inbox.Select(m => m.Forwarded)).OfType<Contact>();
        foreach (var contact in areas.Distinct())
        {
            string? type = observations.FirstOrDefault(o => o.Area == contact && o.Type != null)?.Type;
            if (!contact.Environmental && recipient.Objective?.Contest?.Kind is BattleKind.Position or BattleKind.Endurance)
            {
                // Only these classifications come from a direct measurement of the other side's unit.
                // Unclassified contacts can also be radio transmissions or equipment signals.
                if (type is "Наземная платформа" or "Воздушная платформа" or "Станция") type += " противника";
                type ??= "Контакт · тип неизвестен";
            }
            yield return (contact, type ?? (contact.Environmental ? "Среда" : "Оценка"));
        }
    }

    private void DrawEstimates(ActorView recipient)
    {
        bool distant = zoom < 1.45f, visibleArchive = false;
        // Paint fresh reports above the archive, without combining their identities.
        foreach (var (contact, type) in KnownEstimates(recipient).OrderBy(c => !Stale(c.Area.SampleUs)))
        {
            bool old = Stale(contact.SampleUs);
            // Opaque light ink cannot accumulate into a dark band where old rings meet.
            var tint = old ? new Color("8c978e") : Bronze;
            Plane.Region(contact.Estimate, contact.ErrorM, new Color(tint, old ? .055f : .27f));
            if (!episode.Terrain.Contains(contact.Estimate)) continue;
            var center = MapPoint(contact.Estimate);
            if (old)
            {
                float radius = distant ? 6 : 8;
                mapCanvas.DrawCircle(center, 1, tint);
                for (int i = 0; i < 6; i++)
                    mapCanvas.DrawArc(center, radius, i * Mathf.Tau / 6, (i + .55f) * Mathf.Tau / 6, 4, tint, 1, true);
                if (distant)
                {
                    visibleArchive |= MapBounds.Grow(radius).HasPoint(center);
                    continue;
                }
            }
            else
            {
                mapCanvas.DrawCircle(center, 2, tint);
                Ring(mapCanvas, center, 10, tint, false);
            }
            Caption(center, $"{type} · {(old ? "архив · " : "")}{Age(contact.SampleUs)}{HeightText(contact.AltitudeM)}",
                tint, old ? ArchivedEstimate : 0);
        }
        if (visibleArchive) MapNote("Архивные оценки · время замера и источник — при наведении");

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
            var (label, stale) = MachineLabel(row);
            Plane.Region(sample.Pose.Position, sample.ErrorM, new Color(stale ? Muted : Team(index), .25f));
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
            if (showTask && ReportedCarrier(recipient)?.Vehicle == row.Vehicle)
            {
                DrawPennant(Plane, sample.Pose.Position, labels);
                label += $" · флаг · снимок {Age(sample.SampleUs)} назад";
            }
            MarkMachine(index, sample.Pose, sample.Flight, label, stale);
        }
        if (unanchored.Count == 0) return;
        const string arrows = "→↘↓↙←↖↑↗";
        var directions = unanchored.Select(o => o.Sector!.Value).Distinct().Order()
            .Select(i => $"{arrows[i]} {Directions[i]}");
        long first = unanchored.Min(o => o.SampleUs), last = unanchored.Max(o => o.SampleUs);
        string age = first == last ? Age(first) : $"{Age(last)} – {Age(first)}";
        MapNote($"Секторы без точки · {(Stale(last) ? "архив · " : "")}{age} назад   {string.Join("  ", directions)}");
    }

    private static void Ring(Control mapCanvas, Vector2 p, float radius, Color tint, bool old)
    {
        if (!old) mapCanvas.DrawArc(p, radius, 0, Mathf.Tau, 40, tint, 1.5f, true);
        else
            for (int i = 0; i < 12; i++)
                mapCanvas.DrawArc(p, radius, i * Mathf.Tau / 12, (i + .6f) * Mathf.Tau / 12, 4, tint, 2, true);
    }

    private static string HeightText(double? z) => z is { } h ? $" · Z {Measure(h)} м" : "";

    private (string Text, bool Stale) MachineLabel(VehicleRow row)
    {
        if (row.Sample is { } sample && PositionTime(sample) is { } time &&
            (!sample.NavigationAvailable || Stale(time)))
        {
            var position = episode.Finished ? ArchivedPosition(view, time) : null;
            return ($"{row.Vehicle} · архив · {position ?? Age(time)}", true);
        }

        string title = row.Vehicle;
        if ((row.World?.Ground ?? row.Sample?.Ground) == GroundOrder.Off) title += " · привод выключен";
        if ((row.World?.Flight ?? row.Sample?.Flight) != null)
            return (title + HeightText(row.World?.Z ?? row.Sample?.AltitudeM), false);
        if (row.Station && row.HasPayload == false) return ($"{title} · станция", false);
        var state = PayloadState(row.HasPayload == true, row.Payload == true,
            row.World?.Charges ?? row.Sample!.Charges, row.World?.Durability);
        return (title + state.Marker, false);
    }

    private void MarkMachine(int index, Pose pose, FlightStatus? flight, string label,
        bool stale, Machine? actual = null, float scale = 1, bool crowded = false, float? inset = null)
    {
        if (OverviewGrouped(roster[index].Vehicle)) return;
        var point = MapPoint(pose.Position);
        Color tint = stale ? Muted : Team(index);
        var row = roster[index];
        if (showTask && row.Guidance is { } destination &&
            episode.Terrain.Contains(destination) && (actual == null || selected == index))
        {
            var target = MapPoint(destination);
            if (point.DistanceTo(target) > 26)
            {
                mapCanvas.DrawDashedLine(point.MoveToward(target, 20), target, tint, 2, 6);
            }
        }
        bool model = false;
        if (actual == null || !contours)
        {
            model = DrawModel(index, pose, stale, scale, out var bounds, out var modelCaption);
            if (model)
            {
                inset = Math.Max(point.Y - bounds.Position.Y, bounds.End.Y - point.Y);
                if (selected == index)
                    label += " · " + TeamPresentation.For(row.Side, TeamSides).Name + " · " + modelCaption;
                else if (zoom >= 4 && !crowded) label += " · " + modelCaption;
            }
            else
            {
                Color skin = actual == null ? Colors.White : Color.FromString(actual.Skin, Colors.White);
                string station = actual != null ? StationSign(actual) :
                    row.Station ? "СТ" : "";
                var icon = new MapIcon(pose.Heading, TeamPresentation.For(row.Side, TeamSides).Marker, station,
                    flight == null ? null : actual?.Wing ?? flight.Mode == AirMode.Wing, skin);
                KeepMapUnitBounds(row.Vehicle,DrawIcon(mapCanvas, point, tint, icon, scale));
            }
        }
        if (!model && (selected == index || stale))
        {
            float radius = 4 + 17 * scale;
            Ring(mapCanvas, point, radius, tint, stale);
            KeepMapUnitBounds(row.Vehicle,new Rect2(point-Vector2.One*radius,Vector2.One*radius*2));
            if (inset is { } marker) inset = Math.Max(marker, radius);
        }
        Caption(point, label, tint, selected == index ? 3 : crowded ? NearbyOnly : 1, inset,
            stale ? $"{row.Vehicle} · архив" : row.Vehicle);
    }

    private const float IconRadius = 16;
    private readonly record struct MapIcon(double Heading, TeamMarker Marker, string Station, bool? Wing, Color Skin,
        MapGlyph? Glyph = null);

    private static Rect2 DrawIcon(Control mapCanvas, Vector2 point, Color tint, MapIcon icon, float scale = 1)
    {
        if (icon.Glyph is { } glyph) return glyph.Draw(mapCanvas, point, 28 * scale, tint, icon.Marker);
        var size = Vector2.One * scale;
        mapCanvas.DrawSetTransform(point, (float)icon.Heading, size);
        TeamSymbols.Draw(mapCanvas, Vector2.Zero, IconRadius, icon.Marker, Colors.White);
        TeamSymbols.Draw(mapCanvas, Vector2.Zero, 15, icon.Marker, tint);
        mapCanvas.DrawColoredPolygon([new(16,-5), new(23,0), new(16,5)], tint);
        if (icon.Station.Length > 0)
        {
            mapCanvas.DrawSetTransform(point, 0, size);
            mapCanvas.DrawLine(new(-6,8), new(6,8), icon.Skin, 2);
            mapCanvas.DrawString(AtlasUi.Bold, new(-13, 5), icon.Station, HorizontalAlignment.Center, 26, 12, Colors.White);
        }
        else if (icon.Wing == null)
        {
            mapCanvas.DrawRect(new Rect2(-8,-8,16,3), Colors.White);
            mapCanvas.DrawRect(new Rect2(-8,5,16,3), Colors.White);
            mapCanvas.DrawRect(new Rect2(-7,-3,12,6), icon.Skin);
            mapCanvas.DrawLine(Vector2.Zero, new(11,0), Colors.White, 2);
        }
        else if (icon.Wing.Value)
        {
            mapCanvas.DrawColoredPolygon([new(-7,-11), new(11,0), new(-7,11), new(-3,0)], Colors.White);
            mapCanvas.DrawLine(new(-3,0), new(5,0), icon.Skin, 3);
        }
        else
        {
            foreach (var rotor in new Vector2[] { new(-6,-6), new(-6,6), new(6,6), new(6,-6) })
            {
                mapCanvas.DrawLine(Vector2.Zero, rotor, Colors.White, 2);
                mapCanvas.DrawCircle(rotor, 3, Colors.White, true, -1, true);
            }
            mapCanvas.DrawCircle(Vector2.Zero, 3, icon.Skin);
        }
        mapCanvas.DrawSetTransform(Vector2.Zero);
        var envelope=new Rect2(point-Vector2.One*IconRadius*scale,Vector2.One*IconRadius*scale*2);
        foreach(var corner in new Vector2[]{new(16,-5),new(23,0),new(16,5)})
            envelope=envelope.Expand(point+(corner*scale).Rotated((float)icon.Heading));
        return envelope;
    }

    // Place captions after all visible symbols. The selected vehicle and objective
    // get first choice; coincident vehicles keep their actual positions.
    private readonly record struct MapCaption(Vector2 At, string Text, Color Color, int Priority, float? Inset = null,
        string? ShortText = null);
    private readonly List<MapCaption> captions = [];

    private void Caption(Vector2 point, string text, Color color, int priority = 0, float? inset = null,
        string? shortText = null)
    {
        if (!MapBounds.Grow(1).HasPoint(point)) return;
        labels.Add(new Rect2(point - Vector2.One * 10, Vector2.One * 20));
        captions.Add(new(point, text, color, priority, inset, shortText));
    }

    private static void DrawCaptions(Control mapCanvas, List<Rect2> labels, List<MapCaption> captions,
        List<Rect2>? covered = null)
    {
        var bounds = new Rect2(Vector2.One * 8, mapCanvas.Size - Vector2.One * 16);
        var font = AtlasUi.Bold;
        const TextServer.LineBreakFlag wrap = TextServer.LineBreakFlag.WordBound |
            TextServer.LineBreakFlag.Adaptive | TextServer.LineBreakFlag.TrimStartEdgeSpaces |
            TextServer.LineBreakFlag.TrimEndEdgeSpaces;
        List<(Rect2 Box, string Text, Color Color, int Size, bool Strong)> placed = [];
        List<(Vector2 At, Rect2 Box)> labeledArchives = [];
        List<Vector2> unlabeledArchives = [];
        foreach (var caption in captions.OrderByDescending(c => c.Priority))
        {
            var (at, fullText, color, priority, inset, shortText) = caption;
            bool strong = priority >= 3;
            int fontSize = strong ? 14 : 12;
            float fullWidth = Math.Clamp(font.GetStringSize(fullText, fontSize: fontSize).X + 16, 44, 258);
            float fullHeight = Math.Max(22, font.GetMultilineStringSize(fullText, HorizontalAlignment.Center,
                fullWidth - 14, fontSize, 3, wrap).Y + 5);
            bool closeNeighbor = strong && captions.Any(other => other != caption && other.ShortText != null &&
                Math.Abs(other.At.X - at.X) < fullWidth / 2 + 24 &&
                Math.Abs(other.At.Y - at.Y) < Math.Max(inset ?? 17, 13) + fullHeight + 24);
            string text = shortText != null && (!strong || closeNeighbor) ? shortText : fullText;
            bool nearby = priority == NearbyOnly || priority == ArchivedEstimate &&
                labeledArchives.Any(p => p.At.DistanceTo(at) < 90) &&
                captions.Count(c => c.Priority == ArchivedEstimate && c.At.DistanceTo(at) < 90) >= 3;
            bool found = false;
            // A selected long model name may use the concise label when the
            // surrounding units leave no room. Full detail stays in its tooltip/card.
            foreach (string candidate in strong && shortText != null && text != shortText ? new[] { text, shortText } : new[] { text })
            {
                float limit = strong ? 258 : 210;
                float width = Math.Clamp(font.GetStringSize(candidate, fontSize: fontSize).X + 16, 44, limit);
                float height = Math.Max(22, font.GetMultilineStringSize(candidate, HorizontalAlignment.Center,
                    width - 14, fontSize, 3, wrap).Y + 5);
                float clearance = Math.Max(inset ?? (priority is 0 or ArchivedEstimate ? 8 : 17), 13) + 7;
                int tiers = strong || priority == 2 ? 4 : nearby ? 2 : 3;
                for (int attempt = 0; attempt < tiers * 6; attempt++)
                {
                    int tier = attempt / 6;
                    bool below = (attempt % 2 == 0) != (priority == 2);
                    int side = attempt % 6 / 2;
                    float shift = side == 0 ? 0 : (side == 1 ? -1 : 1) * Math.Min(54, width * .32f);
                    float x = Math.Clamp(at.X - width / 2 + shift, bounds.Position.X, bounds.End.X - width);
                    float dy = clearance + tier * 24;
                    var box = new Rect2(x, below ? at.Y + dy : at.Y - dy - height, width, height);
                    if (!bounds.Encloses(box) || labels.Any(r => r.Intersects(box))) continue;
                    var edge = new Vector2(Math.Clamp(at.X, box.Position.X + 5, box.End.X - 5),
                        below ? box.Position.Y : box.End.Y);
                    if (nearby && at.DistanceTo(edge) > clearance + 54) continue;
                    if (priority == ArchivedEstimate) labeledArchives.Add((at, box));
                    labels.Add(box.Grow(3));
                    if (dy > clearance + 3 || Math.Abs(edge.X - at.X) > 12 || priority <= 0)
                    {
                        var start = at + (below ? Vector2.Down : Vector2.Up) * (inset ?? 10);
                        mapCanvas.DrawLine(start, edge, new Color(color, .65f), 1, true);
                    }
                    placed.Add((box, candidate, color, fontSize, strong));
                    found = true;
                    break;
                }
                if (found) break;
            }
            if (priority == ArchivedEstimate && !found) unlabeledArchives.Add(at);
        }
        foreach (var (at, box) in labeledArchives)
        {
            if (!unlabeledArchives.Any(p => p.DistanceTo(at) < 90)) continue;
            const string hint = "Наведите курсор на отметки";
            float width = font.GetStringSize(hint, fontSize: 12).X + 16;
            float x = Math.Clamp(box.GetCenter().X - width / 2, bounds.Position.X, bounds.End.X - width);
            bool below = box.Position.Y > at.Y;
            var area = new Rect2(x, below ? box.End.Y + 4 : box.Position.Y - 26, width, 22);
            if (!bounds.Encloses(area) || labels.Any(r => r.Intersects(area))) continue;
            labels.Add(area);
            placed.Add((area, hint, AtlasUi.Deep, 12, false));
            break;
        }
        // Draw leaders before plates, so they never paint over a label.
        foreach (var (box, text, color, fontSize, strong) in placed)
        {
            covered?.Add(box);
            mapCanvas.DrawRect(box, strong ? color : new Color("fffdf1ed"));
            if (!strong)
            {
                mapCanvas.DrawRect(box, new Color(color, .30f), false, 1);
                mapCanvas.DrawRect(new Rect2(box.Position, new Vector2(2, box.Size.Y)), color);
            }
            mapCanvas.DrawMultilineString(font, box.Position + new Vector2(7, fontSize + 2), text,
                HorizontalAlignment.Center, box.Size.X - 14, fontSize, 3, strong ? AtlasUi.White : Ink, wrap);
        }
    }
}
