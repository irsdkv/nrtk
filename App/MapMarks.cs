using Godot;

namespace Nrtk;

public partial class Battle
{
    private readonly List<Rect2> labels = [];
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
            MarkMachine(index, machine.Pose, label, false, machine, scale, crowded, inset);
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

    private static IEnumerable<(Contact Area, string Type, bool Unclassified)> KnownEstimates(ActorView recipient)
    {
        // Retained estimates may predate the latest portion of a sensor stream.
        var observations = recipient.Streams.SelectMany(s => s.Slice.Observations);
        var areas = observations.Select(o => o.Area)
            .Concat(recipient.Streams.Select(s => s.LastContact))
            .Concat(recipient.Inbox.Select(m => m.Forwarded)).OfType<Contact>();
        foreach (var contact in areas.Distinct())
        {
            string? type = observations.FirstOrDefault(o => o.Area == contact && o.Type != null)?.Type;
            bool unclassified = type == null && !contact.Environmental;
            if (!contact.Environmental && recipient.Objective?.Contest?.Kind is BattleKind.Position or BattleKind.Endurance)
            {
                // Only these classifications come from a direct measurement of the other side's unit.
                // Unclassified contacts can also be radio transmissions or equipment signals.
                if (type is "Наземная платформа" or "Воздушная платформа" or "Станция") type += " противника";
                type ??= "Контакт · тип неизвестен";
            }
            yield return (contact, type ?? (contact.Environmental ? "Среда" : "Оценка"), unclassified);
        }
    }

    private void DrawEstimates(ActorView recipient)
    {
        mapContactMarks.Clear();
        bool distant = zoom < 1.45f, visibleArchive = false;
        foreach (var (contact, _, _) in KnownEstimates(recipient))
        {
            bool old = Stale(contact.SampleUs);
            var tint = old ? new Color("8c978e") : Bronze;
            Plane.Region(contact.Estimate, contact.ErrorM, new Color(tint, old ? .055f : .27f));
        }

        var unanchored = new List<Observation>();
        bool announced = false;
        foreach (int index in Enumerable.Range(0, roster.Length).OrderBy(i => i == selected))
        {
            var row = roster[index];
            if (row.Position == null && row.AnnouncedStart is { } initial && episode.Terrain.Contains(initial))
            {
                var at = MapPoint(initial);
                Ring(mapCanvas, at, 9, Muted, true);
                KeepMapUnitBounds(row.Vehicle, new Rect2(at - Vector2.One * 11, Vector2.One * 22));
                if (showCallsigns)
                    Caption(at, $"{row.Vehicle} · исходное 00:00", Muted, index == selected ? 0 : NearbyOnly, 11);
                announced = true;
            }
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
            MarkMachine(index, sample.Pose, label, stale);
        }
        if (announced) MapNote("Пунктирные круги — исходное размещение 00:00; нынешнее положение не подтверждено.");
        // Paint fresh reports above the archive, without combining their identities.
        foreach (var (contact, type, unclassified) in KnownEstimates(recipient).OrderBy(c => !Stale(c.Area.SampleUs)))
        {
            bool old = Stale(contact.SampleUs);
            // Opaque light ink cannot accumulate into a dark band where old rings meet.
            var tint = old ? new Color("8c978e") : Bronze;
            if (!episode.Terrain.Contains(contact.Estimate)) continue;
            var center = MapPoint(contact.Estimate);
            float hitRadius = old ? distant ? 6 : 8 : 11.2f;
            if (MapBounds.Grow(hitRadius).HasPoint(center)) mapContactMarks.Add((contact,type,center));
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
                labels.Add(MapGlyph.Contact(type).Draw(mapCanvas, center, 20, tint, null));
            }
            Caption(center, $"{type} · {(old ? "архив · " : "")}{Age(contact.SampleUs)}{HeightText(contact.AltitudeM)}",
                tint, old ? ArchivedEstimate : 0,
                shortText: old && unclassified ? $"архив · {Age(contact.SampleUs)}" : null);
        }
        if (visibleArchive) MapNote("Архивные оценки · время замера и источник — при наведении");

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
        return (title + MapPayloadMarker(row), false);
    }

    private void MarkMachine(int index, Pose pose, string label,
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
                modelCaption = modelCaption.Replace("в. ", "в.\u00a0");
                inset = Math.Max(point.Y - bounds.Position.Y, bounds.End.Y - point.Y);
                if (selected == index)
                    label += " · " + TeamPresentation.For(row.Side, TeamSides).Name + " · " + modelCaption;
                else if (zoom >= 4 && !crowded) label += " · " + modelCaption;
            }
            else
            {
                var drawing = ModelDrawing(row);
                var glyph = drawing == null ? new MapGlyph(null, MapGlyph.Domain.Unknown, MapGlyph.Tool.Unknown)
                    : MapGlyph.From(drawing);
                var icon = new MapIcon(TeamPresentation.For(row.Side, TeamSides).Marker, glyph);
                KeepMapUnitBounds(row.Vehicle,DrawIcon(mapCanvas, point, tint, icon, scale));
            }
        }
        if (!model && (selected == index || stale))
        {
            float radius = 4 + 17 * scale;
            if (stale) Ring(mapCanvas, point, radius, tint, true);
            if (selected == index) MapGlyph.Selection(mapCanvas, point, 28 * scale, tint);
            KeepMapUnitBounds(row.Vehicle,new Rect2(point-Vector2.One*radius,Vector2.One*radius*2));
            if (inset is { } marker) inset = Math.Max(marker, radius);
        }
        if (showCallsigns)
            Caption(point, label, tint, selected == index ? 3 : crowded ? NearbyOnly : 1, inset,
                stale ? $"{row.Vehicle} · архив" : row.Vehicle);
    }

    private const float IconRadius = 16;
    private readonly record struct MapIcon(TeamMarker Marker, MapGlyph Glyph, float Size = 28);

    private static Rect2 DrawIcon(Control canvas, Vector2 point, Color tint, MapIcon icon, float scale = 1) =>
        icon.Glyph.Draw(canvas, point, icon.Size * scale, tint, icon.Marker);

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

    // Subtract only foreground indicator envelopes; caption placement stays unchanged.
    private static IEnumerable<(Vector2 From, Vector2 To)> CaptionLeaderParts(
        Vector2 start, Vector2 end, IEnumerable<Rect2> foreground)
    {
        static bool Axis(float start, float delta, float min, float max, ref float enter, ref float exit)
        {
            if (delta == 0) return start >= min && start <= max;
            float a = (min - start) / delta, b = (max - start) / delta;
            enter = Math.Max(enter, Math.Min(a, b));
            exit = Math.Min(exit, Math.Max(a, b));
            return enter <= exit;
        }
        var delta = end - start;
        var hidden = new List<(float Enter, float Exit)>();
        foreach (var rect in foreground)
        {
            float enter = 0, exit = 1;
            if (Axis(start.X, delta.X, rect.Position.X, rect.End.X, ref enter, ref exit) &&
                Axis(start.Y, delta.Y, rect.Position.Y, rect.End.Y, ref enter, ref exit)) hidden.Add((enter, exit));
        }
        float cursor = 0;
        foreach (var (enter, exit) in hidden.OrderBy(p => p.Enter))
        {
            if (enter > cursor) yield return (start.Lerp(end, cursor), start.Lerp(end, enter));
            cursor = Math.Max(cursor, exit);
        }
        if (cursor < 1) yield return (start.Lerp(end, cursor), end);
    }

    private static void DrawCaptions(Control mapCanvas, List<Rect2> labels, List<MapCaption> captions,
        List<Rect2>? covered = null, IEnumerable<Rect2>? foreground = null)
    {
        var protectedRects = foreground?.Select(r => r.Grow(1)).ToArray() ?? [];
        var bounds = new Rect2(Vector2.One * 8, mapCanvas.Size - Vector2.One * 16);
        var font = AtlasUi.Bold;
        const TextServer.LineBreakFlag wrap = TextServer.LineBreakFlag.WordBound |
            TextServer.LineBreakFlag.Adaptive | TextServer.LineBreakFlag.TrimStartEdgeSpaces |
            TextServer.LineBreakFlag.TrimEndEdgeSpaces;
        List<(Rect2 Box, string Text, Color Color, int Size, bool Strong)> placed = [];
        List<(Vector2 At, string Text)> labeledArchives = [];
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
            if (priority == ArchivedEstimate && shortText != null &&
                labeledArchives.Any(p => p.Text == text && p.At.DistanceTo(at) < 90)) continue;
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
                    if (priority == ArchivedEstimate) labeledArchives.Add((at, text));
                    labels.Add(box.Grow(3));
                    if (dy > clearance + 3 || Math.Abs(edge.X - at.X) > 12 || priority <= 0)
                    {
                        var start = at + (below ? Vector2.Down : Vector2.Up) * (inset ?? 10);
                        foreach (var (from, to) in CaptionLeaderParts(start, edge, protectedRects))
                            mapCanvas.DrawLine(from, to, new Color(color, .65f), 1, true);
                    }
                    placed.Add((box, candidate, color, fontSize, strong));
                    found = true;
                    break;
                }
                if (found) break;
            }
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
