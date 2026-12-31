using Godot;

namespace Nrtk;

public partial class Battle
{
    private enum SummaryKind { Zone, Publication, Estimate, Unit }

    private sealed record SummaryMark(SummaryKind Kind, Point Center, double Radius, string Text,
        Color Tint, bool Old = false, MapIcon? Icon = null, bool Flag = false, bool? Destroyed = null,
        MapGlyph? ContactGlyph = null, Vector2? DisplayAt = null);

    private static string Measurement(long ageUs, double error, bool old, string? position = null)
    {
        string accuracy = error > 0 ? $" · ±{Measure(error)} м" : "";
        if (position != null) accuracy = accuracy.Replace(' ', '\u00a0');
        return (old ? "архив · " : "") + (position ?? $"{ageUs / 1e6:0.#} с назад") + accuracy;
    }

    private static SummaryMark Publication(BoardRevision mark, long now, long? lifetime = null)
    {
        long age = now - mark.ObservedUs;
        bool old = age >= lifetime;
        return new(SummaryKind.Publication, mark.Position, mark.ErrorM,
            $"{mark.Id} · {Measurement(age, mark.ErrorM, old)}", old ? Muted : new Color("5a4485"), old);
    }

    // The side service has no collective telemetry, private reports or actor-specific expiry.
    private static List<SummaryMark> SideSymbols(SideView side) =>
        [.. KnownZones(side.Objective), .. side.Marks.Select(m => Publication(m, side.NowUs))];

    private static Control CreateSideMap(SideView side)
    {
        var frame = SummaryMap(new(702, 602), side.Map, side.NowUs, SideSymbols(side), left: 0);
        void Key(string name, int y, Color tint) =>
            AtlasUi.Place(frame, AtlasUi.Text(name, 13, tint, true), 602, y, 100, 28)
                .HorizontalAlignment = HorizontalAlignment.Center;
        var goal = side.Objective;
        if (goal.Contest?.Kind == BattleKind.Elimination) Key("БЕЗ ЗОНЫ", 136, Bronze);
        else if (goal.Contest?.Kind == BattleKind.Flag)
        {
            Key("РАДИУС БАЗ", 108, Bronze);
            Key($"Атака {goal.Contest.HomeRadiusM:0.#} м", 136, Bronze);
            Key($"Оборона {goal.RadiusM:0.#} м", 162, Bronze);
        }
        else
        {
            Key(goal.Contest == null ? "ЗОНА ЦЕЛИ" : "ПОЗИЦИЯ", 108, Bronze);
            Key($"{goal.RadiusM:0.#} м", 136, Ink);
            Key("Радиус", 162, Muted);
        }
        Key("ПУБЛИКАЦИИ", 259, new Color("5a4485"));
        Key($"{side.Marks.Length}", 287, Ink);
        Key("±  Ошибка", 337, Ink);
        Key("Горизонтали", 466, Ink);
        Key($"через {Relief.Interval} м", 494, Muted);
        return frame;
    }

    private Control CreateResearchMap(Vector2I size, IReadOnlySet<string> destroyed)
    {
        var scenario = episode.Scenario;
        var map = new MapBrief(scenario.Map, scenario.Environment.StartSecond, scenario.DurationUs);
        List<SummaryMark> symbols = [.. WorldZones(episode)];
        foreach (var machine in episode.Machines)
        {
            var icon = new MapIcon(TeamPresentation.For(machine.Side, TeamSides).Marker,
                MapGlyph.From(episode.ResearchMapDrawing(machine.Vehicle)));
            symbols.Add(new(SummaryKind.Unit, machine.Pose.Position, 0, machine.Vehicle, TeamSymbols.Color(machine.Side, TeamSides),
                Icon: icon, Destroyed: destroyed.Contains(machine.Vehicle)));
        }
        return SummaryMap(size, map, episode.NowUs, symbols, worldCarrier: WorldCarrier());
    }

    private IEnumerable<SummaryMark> ActorSymbols(ActorView recipient, IEnumerable<string> knownSides)
    {
        var assignment = recipient.Assignment!;
        long lifetime = assignment.MaxAgeUs;
        if (recipient.Objective is { } goal)
            foreach (var zone in KnownZones(goal)) yield return zone;
        foreach (var entry in recipient.Marks) yield return Publication(entry.Mark, recipient.NowUs, lifetime);
        foreach (var (area, type, _) in KnownEstimates(recipient))
        {
            long age = recipient.NowUs - area.SampleUs;
            bool old = age >= lifetime;
            yield return new(SummaryKind.Estimate, area.Estimate, area.ErrorM,
                $"{type} · {Measurement(age, area.ErrorM, old)}", old ? Muted : Bronze, old,
                ContactGlyph: MapGlyph.Contact(type));
        }
        foreach (var sample in recipient.Peers.Select(p => p.State).Append(recipient.Self))
        {
            if (sample == null || PositionTime(sample) is not { } time) continue;
            long age = recipient.NowUs - time;
            bool old = !sample.NavigationAvailable || age >= lifetime;
            var icon = new MapIcon(TeamPresentation.For(assignment.Side, knownSides).Marker,
                episode.KnownMapDrawing(recipient.Actor, sample.Vehicle) is { } drawing ? MapGlyph.From(drawing)
                    : new MapGlyph(null, MapGlyph.Domain.Unknown, MapGlyph.Tool.Unknown));
            bool flag = ReportedCarrier(recipient)?.Vehicle == sample.Vehicle;
            string label = flag ? $"{sample.Vehicle} · флаг" : sample.Vehicle;
            var position = old ? ArchivedPosition(recipient, time) : null;
            yield return new(SummaryKind.Unit, sample.Pose.Position, sample.ErrorM,
                $"{label} · {Measurement(age, sample.ErrorM, old, position)}", old ? Muted : TeamSymbols.Color(assignment.Side, knownSides), old, icon, flag);
        }
    }

    private sealed partial class SummaryCanvas : Control
    {
        public readonly List<(Vector2 At, string Text)> Archives = [];
        public readonly List<(Vector2 At, string Text)> Equipment = [];

        public override string _GetTooltip(Vector2 atPosition)
        {
            var near = Equipment.Where(m => m.At.DistanceTo(atPosition) <= 19)
                .OrderBy(m => m.At.DistanceTo(atPosition)).Select(m => m.Text).ToList();
            const int limit = 16;
            string equipment = string.Join("\n", near.Take(limit));
            if (near.Count > limit) equipment += $"\nЕщё машин · {near.Count - limit}. Подробности — «Техника»";
            return string.Join("\n", new[] { equipment, ArchiveHint(atPosition, Archives, result: true, limit: 3) }.Where(t => t.Length > 0));
        }
    }

    private static Control SummaryMap(Vector2I size, MapBrief brief, long now, List<SummaryMark> symbols,
        int left = 16, Point? worldCarrier = null)
    {
        var ground = new Terrain(brief.MapId);
        int side = size.Y;
        var relief = Relief.Render(ground, side);
        var frame = new ColorRect { Color = AtlasUi.Paper, Size = size, MouseFilter = MouseFilterEnum.Ignore };
        var clip = AtlasUi.Place(frame, new Control { ClipContents = true, MouseFilter = MouseFilterEnum.Ignore },
            left, 0, side, side);
        var canvas = AtlasUi.Place(clip, new SummaryCanvas { MouseFilter = MouseFilterEnum.Ignore }, 0, 0, side, side);
        var plane = new MapPlane(canvas, ground, side / (float)ground.Width, Vector2.Zero);
        foreach (var mark in symbols)
        {
            if (!ground.Contains(mark.Center)) continue;
            if (mark.Kind == SummaryKind.Estimate)
                canvas.Archives.Add((plane.At(mark.Center), $"{mark.Text}\n{PositionText(mark.Center)}"));
            if (mark.Icon is { } icon)
                canvas.Equipment.Add((mark.DisplayAt ?? plane.At(mark.Center), mark.Text + " · " + icon.Glyph.Caption +
                    (mark.Destroyed is { } destroyed ? destroyed ? " · основа разрушена" : " · основа не разрушена" :
                        now > 0 ? " · известная сборка на старте" : "") +
                    (mark.DisplayAt is { } display && display.DistanceTo(plane.At(mark.Center)) > 4
                        ? "\n" + PositionText(mark.Center) + " · исходная точка у штриха" : "")));
        }
        if (canvas.Archives.Count > 0 || canvas.Equipment.Count > 0) canvas.MouseFilter = MouseFilterEnum.Pass;

        canvas.Draw += () =>
        {
            var bounds = new Rect2(Vector2.Zero, canvas.Size);
            canvas.DrawTextureRect(relief.Texture, bounds, false);
            canvas.DrawRect(bounds, AtlasUi.Rule, false);
            List<Rect2> occupied = [];
            List<MapCaption> tags = [];
            foreach (var s in symbols)
            {
                if (!ground.Contains(s.Center)) continue;
                float r = s.Kind == SummaryKind.Unit ? s.DisplayAt != null ? 12.5f : 22 : 11;
                occupied.Add(new Rect2((s.DisplayAt ?? plane.At(s.Center)) - Vector2.One * r, Vector2.One * 2 * r));
            }
            plane.DrawGrid(occupied);
            if (worldCarrier is { } carrier) DrawPennant(plane, carrier, occupied);
            string title = $"{ground.Name}  ·  {TimeSpan.FromSeconds(brief.SecondOfDay(now)):hh\\:mm\\:ss}";
            var name = new Rect2(34, 24, AtlasUi.Bold.GetStringSize(title, fontSize: 13).X + 20, 30);
            if (!occupied.Any(r => r.Intersects(name)))
            {
                canvas.DrawRect(name, AtlasUi.Deep);
                canvas.DrawString(AtlasUi.Bold, name.Position + new Vector2(10, 20), title, fontSize: 13, modulate: AtlasUi.White);
                occupied.Add(name);
            }
            int distance = new[] { 80, 50, 40, 20, 10 }.First(d => d * plane.ScaleM <= 82);
            float width = distance * plane.ScaleM;
            var scale = new Rect2(33, side - 34, width + 65, 24);
            if (!occupied.Any(r => r.Intersects(scale)))
            {
                canvas.DrawRect(scale, new Color("fffdf4de"));
                canvas.DrawRect(new Rect2(42, side - 25, width, 6), Ink);
                canvas.DrawRect(new Rect2(42 + width / 2, side - 24, width / 2 - 1, 4), Colors.White);
                canvas.DrawString(AtlasUi.Bold, new(48 + width, side - 17), $"{distance} м", fontSize: 13, modulate: Ink);
                occupied.Add(scale);
            }
            var north = new Rect2(side - 42, 23, 31, 50);
            if (!occupied.Any(r => r.Intersects(north)))
            {
                canvas.DrawString(AtlasUi.Bold, new(side - 32, 38), "С", fontSize: 14, modulate: Ink);
                canvas.DrawColoredPolygon([new(side - 27, 42), new(side - 36, 69), new(side - 27, 63), new(side - 18, 69)], Ink);
                occupied.Add(north);
            }
            foreach (var (at, height) in relief.Labels)
            {
                var area = new Rect2(at - Vector2.One * 10, Vector2.One * 20);
                if (occupied.Any(r => r.Intersects(area))) continue;
                canvas.DrawCircle(at, 9, Parchment);
                canvas.DrawString(AtlasUi.Body, at + new Vector2(-10, 4), $"{height}", HorizontalAlignment.Center, 20, 12, Bronze);
                occupied.Add(area);
            }
            foreach (var s in symbols.Where(s => s.Kind != SummaryKind.Zone))
                plane.Region(s.Center, s.Radius, new Color(s.Tint, .25f));
            foreach (var s in symbols.OrderBy(s => s.Kind == SummaryKind.Estimate))
            {
                if (s.Kind == SummaryKind.Zone)
                {
                    tags.Add(new(DrawZone(plane, s, occupied), s.Text, s.Tint, 2));
                    continue;
                }
                if (!ground.Contains(s.Center)) continue;
                var actual = plane.At(s.Center);
                var p = s.DisplayAt ?? actual;
                if (s.DisplayAt != null && p.DistanceTo(actual) > 4)
                {
                    var end = p.MoveToward(actual, 12);
                    canvas.DrawLine(actual, end, AtlasUi.White, 3, true);
                    canvas.DrawLine(actual, end, s.Tint, 1, true);
                    canvas.DrawCircle(actual, 2, AtlasUi.White, true, -1, true);
                    canvas.DrawCircle(actual, 1, s.Tint, true, -1, true);
                }
                if (s.Icon is { } icon)
                {
                    if (s.Flag) DrawPennant(plane, s.Center, occupied);
                    if (s.Old) Ring(canvas, p, 19, s.Tint, s.Old);
                    occupied.Add(DrawIcon(canvas, p, s.Destroyed == true ? Muted : s.Tint, icon));
                }
                else if (s.Kind == SummaryKind.Publication)
                    canvas.DrawColoredPolygon([p + new Vector2(0,-9), p + new Vector2(9,0),
                        p + new Vector2(0,9), p + new Vector2(-9,0)], s.Tint);
                else if (!s.Old && s.ContactGlyph is { } contactGlyph)
                    occupied.Add(contactGlyph.Draw(canvas, p, 20, s.Tint, null));
                else
                {
                    canvas.DrawCircle(p, 2, s.Tint);
                    Ring(canvas, p, 10, s.Tint, s.Old);
                }
                int priority = s.Icon != null ? 3 : s.Kind == SummaryKind.Estimate && s.Old ? ArchivedEstimate : 0;
                string label = s.Destroyed == true ? $"{s.Text} · разрушена" : s.Text;
                tags.Add(new(p, label, s.Tint, priority, Inset: s.DisplayAt != null ? 12.5f : null, ShortText: s.Kind == SummaryKind.Unit ? s.Text.Split(" · ")[0] : null));
            }
            DrawCaptions(canvas, occupied, tags);
            // Keep the destruction mark above overlapping units and their leaders.
            foreach (var s in symbols)
            {
                if (s.Destroyed != true || !ground.Contains(s.Center)) continue;
                var p = plane.At(s.Center);
                canvas.DrawCircle(p, 7, Colors.White, true, -1, true);
                canvas.DrawCircle(p, 6, Ink, true, -1, true);
                canvas.DrawLine(p + new Vector2(-3,-3), p + new Vector2(3,3), Colors.White, 2, true);
                canvas.DrawLine(p + new Vector2(-3,3), p + new Vector2(3,-3), Colors.White, 2, true);
            }
        };
        return frame;
    }
}
