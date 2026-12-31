using Godot;

namespace Nrtk;

public partial class Battle
{
    private readonly Dictionary<string, Rect2> mapVitalsRects = [];
    private readonly Dictionary<OverviewGroup, Rect2> groupVitalsRects = [];
    private Episode? mapVitalsEpisode;
    private string? mapVitalsActor;

    private IEnumerable<Rect2> MapIndicatorBounds()
    {
        if (ReferenceEquals(mapVitalsEpisode, episode) && mapVitalsActor == view?.Actor)
            foreach (var rect in mapVitalsRects.Values.Concat(groupVitalsRects.Values)) yield return rect;
        if (ResearchDetectionVisible && ReferenceEquals(detectionEpisode, episode))
            foreach (var rect in detectionRects.Values.Concat(groupDetectionRects.Values)) yield return rect;
    }

    private bool MapVitalsHit(VehicleRow row, Vector2 pointer) =>
        ReferenceEquals(mapVitalsEpisode, episode) && mapVitalsActor == view?.Actor &&
        mapVitalsRects.TryGetValue(row.Vehicle, out var rect) && rect.HasPoint(pointer);

    private bool TryFrameVitalsGroup(Vector2 pointer)
    {
        if (!HasOverviewGroups || !ReferenceEquals(mapVitalsEpisode, episode) || mapVitalsActor != view?.Actor) return false;
        var group = groupVitalsRects.FirstOrDefault(p => p.Value.HasPoint(pointer)).Key;
        return group != null && TryFrameOverviewGroup(group.At);
    }

    private MapDrawing? CurrentVitalsDrawing(VehicleRow row) =>
        view == null && episode.PlayerSide == null && row.World != null
            ? episode.ResearchMapDrawing(row.Vehicle) : null;

    private string VitalsSummary(VehicleRow row) => VitalsWords.Summary(Vitals(row), CurrentVitalsDrawing(row));
    private string VitalsFaultText(VehicleRow row, VitalsFault fault) => VitalsWords.Fault(fault, CurrentVitalsDrawing(row));

    private string MapPayloadMarker(VehicleRow row)
    {
        if (row.HasPayload == false) return " · без модуля";
        if (row.HasPayload != true) return "";
        var fault = VitalsWords.Primary(Vitals(row).Faults.Where(f => f.Tag == "нагрузка"));
        if (fault != null) return " · " + VitalsFaultText(row, fault);
        return (row.World?.Charges ?? row.Sample?.Charges) == 0 ? " · нет зарядов" : "";
    }

    private string MachineVitalsHint(VehicleRow row)
    {
        var reading = Vitals(row);
        string state = reading.Condition switch
        {
            UnitCondition.Lost => "выведена из строя",
            UnitCondition.Damaged when !reading.StructureKnown => "разрушен узел · корпус неизвестен",
            UnitCondition.Damaged => "повреждена" + (reading.Temporary ? " · временный отказ" : ""),
            _ when reading.Temporary => "временный отказ",
            _ when reading.Unavailable => "недоступны узлы",
            UnitCondition.Intact => "повреждений нет",
            _ => "повреждения неизвестны"
        };
        var lines = new List<string> { row.Vehicle + " · " + state, reading.Resources };
        var faults = reading.Faults.OrderBy(f => f.Kind == VitalsFaultKind.Destroyed ? 0 :
            f.Kind == VitalsFaultKind.Damaged ? 1 : f.Kind == VitalsFaultKind.Temporary ? 2 : 3).ToArray();
        string condition = "";
        if (reading.HullFraction is { } hull)
            condition = "Корпус " + (hull is > 0 and < .01 ? "<1%" : $"{hull * 100:0.#}%");
        if (faults.Length > 0)
        {
            var kind = faults[0].Kind;
            var tags = faults.Where(f => f.Kind == kind && (condition == "" || f.Tag != "корпус"))
                .DistinctBy(f => f.Tag).ToArray();
            if (tags.Length > 0)
                condition += (condition == "" ? "" : " · ") +
                    string.Join(" · ", tags.Take(2).Select(f => VitalsFaultText(row, f))) +
                    (tags.Length > 2 ? $" · ещё {tags.Length - 2}" : "");
        }
        if (condition != "") lines.Add(condition);
        lines.Add(reading.SampleUs is not { } sample ? "Полученных снимков нет" : view == null
            ? "Сейчас " + MapTimestamp(sample)
            : $"{(reading.Stale ? "Архивный замер" : "Замер")} {MapTimestamp(sample)} · {HudAge(sample)} назад");
        if (ResearchDetectionVisible) lines.Add(ResearchDetectionLabel(row.Vehicle));
        return string.Join("\n", lines);
    }

    private void DrawMapVitals()
    {
        mapVitalsRects.Clear();
        groupVitalsRects.Clear();
        mapVitalsEpisode = episode;
        mapVitalsActor = view?.Actor;
        // Selection gets the first available space; captions are placed afterwards.
        foreach (var row in roster.OrderByDescending(r => r.Vehicle == Selected.Vehicle))
        {
            if (OverviewGrouped(row.Vehicle) || !TryMapUnitBounds(row.Vehicle, out var body)) continue;
            var reading = Vitals(row);
            bool old = reading.Stale || row.Sample != null && !row.CurrentFix;
            bool detailed = zoom >= 1.45f && !old;
            var badge = old ? null : VitalsBadge.From(reading, CurrentVitalsDrawing(row));
            string tag = old ? "арх" : "";
            float core = badge != null ? 36 : tag.Length > 0 ? 20 + TextWidth(tag) : 26;
            float width = detailed ? Math.Max(core, ResourceWidth(reading.AmmoShort, reading.EnergyShort)) : core;
            detailed &= width <= 60;
            int warnings = old ? 0 : (reading.EmptyAmmo ? 1 : 0) + (reading.EmptyEnergy ? 1 : 0);
            bool warningRow = !detailed && badge != null && warnings > 0;
            if (!detailed) width = Math.Max(core, warnings > 0 ? badge != null ? warnings * 17 : 20 + warnings * 17 : 0);
            float band = badge != null ? 14 : tag.Length > 0 || warnings > 0 || !PlainVitalsRail(reading) ? 10 : 4;
            float height = band + (detailed ? 12 : warningRow ? 10 : 0);
            Rect2? pick = row.Position is { } position ? new Rect2(MapPoint(position) - Vector2.One * 22, Vector2.One * 44) : null;
            if (!TryVitalsSpace(body, new(width, height), out var rect, pick, !detailed))
            {
                detailed = false;
                warningRow = badge != null && warnings > 0;
                width = Math.Max(core, warnings > 0 ? badge != null ? warnings * 17 : 20 + warnings * 17 : 0);
                if (!TryVitalsSpace(body, new(width, band + (warningRow ? 10 : 0)), out rect, pick, true)) continue;
            }
            var rail = new Rect2(rect.Position + new Vector2(0, (band - 4) / 2),
                new(badge == null && tag.Length == 0 && (detailed || warnings == 0) ? rect.Size.X : 16, 4));
            DrawVitalsRail(rail, reading, old, badge == null);
            if (badge is { } sign) DrawFaultBadge(rect.Position + new Vector2(28, band / 2), sign);
            if (tag.Length > 0) IndicatorText(rect.Position + new Vector2(20, 8), tag, Muted, 10);
            if (detailed) DrawResources(rect.Position + new Vector2(1, band + 10), reading);
            else if (!old) DrawDepletion(rect.Position + (warningRow ? new Vector2(1, band + 8) : new Vector2(20, 8)),
                reading.EmptyAmmo, reading.EmptyEnergy);
            labels.Add(rect.Grow(1));
            mapVitalsRects[row.Vehicle] = rect;
        }
        if (!HasOverviewGroups) return;
        foreach (var group in overviewGroups)
        {
            var rows = roster.Where(r => group.Vehicles.Contains(r.Vehicle)).ToArray();
            var known = rows.Select(Vitals).ToArray();
            if (known.Length == 0) continue;
            // The fraction counts actual members with this exact displayed fault,
            // including a member whose other fault won its individual badge.
            var badge = rows.Select(r => VitalsBadge.From(Vitals(r), CurrentVitalsDrawing(r)))
                .Where(b => b != null).OrderBy(b => b!.Value.Priority).FirstOrDefault();
            int count = badge is { } shown ? rows.Count(r => shown.Matches(Vitals(r), CurrentVitalsDrawing(r))) : 0;
            string fraction = badge != null ? $"{count}/{known.Length}" : "";
            var worst = known.OrderBy(v => v.Condition == UnitCondition.Lost ? 0 :
                v.Condition == UnitCondition.Damaged ? 1 : v.Temporary ? 2 : v.Unavailable ? 3 :
                v.Condition == UnitCondition.Unknown ? 4 : 5).First();
            var body = new Rect2(group.At - Vector2.One * (group.Radius + 2), Vector2.One * (group.Radius + 2) * 2);
            bool ammo = known.Any(v => v.EmptyAmmo), energy = known.Any(v => v.EmptyEnergy);
            int warnings = (ammo ? 1 : 0) + (energy ? 1 : 0);
            float band = badge != null ? 14 : warnings > 0 || !PlainVitalsRail(worst) ? 10 : 4;
            float width = badge != null ? 40 + TextWidth(fraction) : warnings > 0 ? 20 + warnings * 17 : 26;
            bool warningRow = badge != null && warnings > 0;
            if (!TryVitalsSpace(body, new(width, band + (warningRow ? 10 : 0)), out var rect, sides: true)) continue;
            DrawVitalsRail(new(rect.Position + new Vector2(0, (band - 4) / 2), new(badge != null || warnings > 0 ? 16 : 26, 4)),
                worst, false, badge == null);
            if (badge is { } sign)
            {
                DrawFaultBadge(rect.Position + new Vector2(28, band / 2), sign);
                IndicatorText(rect.Position + new Vector2(40, 10), fraction, Ink, 10);
            }
            DrawDepletion(rect.Position + (warningRow ? new Vector2(1, band + 8) : new Vector2(20, 8)), ammo, energy, true);
            labels.Add(rect.Grow(1));
            groupVitalsRects[group] = rect;
        }
    }

    private string GroupVitalsHover(Vector2 pointer)
    {
        if (!HasOverviewGroups) return "";
        var group = overviewGroups.FirstOrDefault(g => g.Hit(pointer) ||
            ReferenceEquals(mapVitalsEpisode, episode) && mapVitalsActor == view?.Actor &&
            groupVitalsRects.TryGetValue(g, out var rect) && rect.HasPoint(pointer) ||
            ResearchDetectionVisible && ReferenceEquals(detectionEpisode, episode) &&
            groupDetectionRects.TryGetValue(g, out var eye) && eye.HasPoint(pointer));
        if (group == null) return "";
        var rows = roster.Where(r => group.Vehicles.Contains(r.Vehicle) && OverviewEligible(r)).ToArray();
        var known = rows.Select(Vitals).ToArray();
        if (known.Length == 0) return "";
        var facts = new List<string>();
        void Count(string title, Func<VehicleVitals, bool> match)
        {
            int count = known.Count(match);
            if (count > 0) facts.Add($"{title}: {count}");
        }
        Count("выведено", v => v.Condition == UnitCondition.Lost);
        Count("повреждено", v => v.Condition == UnitCondition.Damaged);
        Count("отказ", v => v.Temporary);
        Count("недоступно", v => v.Unavailable);
        Count("неизвестно", v => !v.StructureKnown);
        var lines = new List<string>
        {
            $"{TeamPresentation.Name(group.Side)} · {known.Length} машин",
            facts.Count == 0 ? "Повреждений нет" : string.Join(" · ", facts)
        };
        int emptyAmmo = known.Count(v => v.EmptyAmmo), emptyEnergy = known.Count(v => v.EmptyEnergy);
        if (emptyAmmo + emptyEnergy > 0) lines.Add($"Без зарядов: {emptyAmmo} · пустая батарея: {emptyEnergy}");
        var times = known.Select(v => v.SampleUs).OfType<long>().Order().ToArray();
        lines.Add(view == null ? "Сейчас " + MapTimestamp(episode.NowUs) : times.Length == 0 ? "Снимков нет" :
            "Замеры " + MapTimestamp(times[0]) + (times[^1] == times[0] ? "" : " – " + MapTimestamp(times[^1])));
        if (ResearchDetectionVisible)
        {
            var signs = rows.Select(r => DetectionSign(episode.ResearchDetection(r.Vehicle))).ToArray();
            lines.Add($"Замер <1 с: {signs.Count(s => s == DetectionMark.Fresh)}/{known.Length}" +
                $" · ранее {signs.Count(s => s == DetectionMark.Past)} · не было {signs.Count(s => s == DetectionMark.None)}" +
                (signs.Contains(DetectionMark.Unknown) ? $" · ? {signs.Count(s => s == DetectionMark.Unknown)}" : ""));
        }
        return string.Join("\n", lines);
    }

    private static float TextWidth(string text) => AtlasUi.Bold.GetStringSize(text, fontSize: 10).X;

    private bool TryVitalsSpace(Rect2 body, Vector2 size, out Rect2 rect, Rect2? pick = null, bool sides = false)
    {
        // Keep equipment, the upper team/observation signs and fixed UI clear.
        var corners = new List<Vector2>(12);
        foreach (float y in new[] { body.End.Y + 3, body.Position.Y - size.Y - 3 })
        foreach (float shift in new[] { 0f, -size.X / 2, size.X / 2 })
            corners.Add(new(body.GetCenter().X - size.X / 2 + shift, y));
        if (sides)
            foreach (float x in new[] { body.End.X + 3, body.Position.X - size.X - 3 })
            foreach (float shift in new[] { 0f, -size.Y, size.Y })
                corners.Add(new(x, body.GetCenter().Y - size.Y / 2 + shift));
        foreach (var corner in corners)
        {
            float x = Mathf.Clamp(corner.X, MapBounds.Position.X + 3, MapBounds.End.X - size.X - 3);
            var candidate = new Rect2(new(x, corner.Y), size);
            // The invisible own pick target can exceed a far glyph. Exclude
            // that exact reservation while preserving the real painted body.
            if (!MapBounds.Encloses(candidate.Grow(1)) || body.Intersects(candidate.Grow(1)) ||
                labels.Any(r => r != pick && r.Intersects(candidate.Grow(1)))) continue;
            rect = candidate;
            return true;
        }
        rect = default;
        return false;
    }

    private static bool PlainVitalsRail(VehicleVitals reading) =>
        reading.Condition == UnitCondition.Intact && !reading.Temporary && !reading.Unavailable;

    private void IndicatorText(Vector2 at, string text, Color tint, int size = 11)
    {
        mapCanvas.DrawStringOutline(AtlasUi.Bold, at, text, fontSize: size, size: 1, modulate: new Color(AtlasUi.White, .92f));
        mapCanvas.DrawString(AtlasUi.Bold, at, text, fontSize: size, modulate: tint);
    }

    private void IndicatorStroke(Vector2[] points, Color tint, float width = 1)
    {
        mapCanvas.DrawPolyline(points, new Color(AtlasUi.White, .9f), width + 2, true);
        mapCanvas.DrawPolyline(points, tint, width, true);
    }

    private void DrawVitalsRail(Rect2 rail, VehicleVitals reading, bool old, bool statusMark = true)
    {
        Color tint = old ? Muted : reading.Condition is UnitCondition.Damaged or UnitCondition.Lost ? Red :
            reading.Temporary ? OutageBlue : reading.Unavailable ? ImpactOrange :
            reading.Condition == UnitCondition.Intact ? Teal : Muted;
        bool unknown = reading.Condition == UnitCondition.Unknown;
        mapCanvas.DrawRect(rail, new Color(Muted, .35f));
        if (unknown)
            for (float x = 0; x < rail.Size.X; x += 6)
                mapCanvas.DrawRect(new(rail.Position + new Vector2(x, 0), new(Math.Min(3, rail.Size.X - x), rail.Size.Y)), tint);
        else mapCanvas.DrawRect(rail, tint);
        if (PlainVitalsRail(reading) || !statusMark) return;
        var at = rail.GetCenter();
        mapCanvas.DrawCircle(at, 4, new Color(AtlasUi.White, .92f), true, -1, true);
        if (reading.Condition == UnitCondition.Lost)
        {
            mapCanvas.DrawLine(at - Vector2.One * 3, at + Vector2.One * 3, tint, 1.5f, true);
            mapCanvas.DrawLine(at + new Vector2(-3, 3), at + new Vector2(3, -3), tint, 1.5f, true);
        }
        else if (reading.Condition == UnitCondition.Damaged)
            mapCanvas.DrawPolyline([at + new Vector2(1, -3), at + new Vector2(-2, 0),
                at + new Vector2(2, 1), at + new Vector2(-1, 3)], tint, 1.5f, true);
        else if (reading.Temporary)
        {
            mapCanvas.DrawArc(at, 3, 0, Mathf.Tau, 12, tint, 1.2f, true);
            mapCanvas.DrawPolyline([at + new Vector2(0, -2), at, at + new Vector2(2, 1)], tint, 1, true);
        }
        else if (unknown || reading.Unavailable)
            IndicatorText(at + new Vector2(-3, 4), reading.Unavailable ? "!" : "?", tint, 10);
    }

    private void DrawFaultBadge(Vector2 at, VitalsBadge badge)
    {
        Color tint = badge.Part == VitalsPart.Vehicle || badge.Kind is VitalsFaultKind.Damaged or VitalsFaultKind.Destroyed ? Red :
            badge.Kind == VitalsFaultKind.Temporary ? OutageBlue : ImpactOrange;
        MapFaultGlyph.Draw(mapCanvas, at, badge, tint);
    }

    private static float ResourceTextWidth(string text) => AtlasUi.Bold.GetStringSize(text, fontSize: 11).X;
    private static float ResourceWidth(string ammo, string energy) => 24 + ResourceTextWidth(ammo) + ResourceTextWidth(energy);

    private void DrawResources(Vector2 at, VehicleVitals reading)
    {
        Color ammo = reading.EmptyAmmo ? Red : Ink, energy = reading.EmptyEnergy ? Red : Ink;
        StockIcon(at - new Vector2(0, 7), ammo, reading.HasPayload == false);
        IndicatorText(at + new Vector2(9, 0), reading.AmmoShort, ammo);
        at.X += 12 + ResourceTextWidth(reading.AmmoShort);
        BatteryIcon(at - new Vector2(0, 6), energy, reading.HasBattery == false, reading.EnergyUj > 0);
        IndicatorText(at + new Vector2(10, 0), reading.EnergyShort, energy);
    }

    private void DrawDepletion(Vector2 at, bool ammo, bool energy, bool group = false)
    {
        if (!ammo && !energy) return;
        // Exact zero only. The group exclamation means some member is empty.
        string mark = group ? "!" : "0";
        if (ammo)
        {
            StockIcon(at - new Vector2(0, 7), Red, false);
            IndicatorText(at + new Vector2(9, 0), mark, Red);
            at.X += 17;
        }
        if (energy)
        {
            BatteryIcon(at - new Vector2(0, 6), Red, false, false);
            IndicatorText(at + new Vector2(10, 0), mark, Red);
        }
    }

    private void StockIcon(Vector2 at, Color tint, bool absent)
    {
        for (int i = 0; i < 3; i++) IndicatorStroke([at + new Vector2(i * 2, 2), at + new Vector2(i * 2, 7)], tint);
        IndicatorStroke([at + new Vector2(0, 2), at + new Vector2(2, 0)], tint);
        if (absent) IndicatorStroke([at + new Vector2(-1, 8), at + new Vector2(6, 0)], tint);
    }

    private void BatteryIcon(Vector2 at, Color tint, bool absent, bool positive)
    {
        IndicatorStroke([at, at + new Vector2(7, 0), at + new Vector2(7, 6), at + new Vector2(0, 6), at], tint);
        IndicatorStroke([at + new Vector2(8, 2), at + new Vector2(8, 4)], tint);
        if (absent) IndicatorStroke([at + new Vector2(-1, 7), at + new Vector2(8, -1)], tint);
        else if (positive) IndicatorStroke([at + new Vector2(4, 1), at + new Vector2(2, 3),
            at + new Vector2(5, 3), at + new Vector2(3, 5)], tint);
    }

    private void DrawVitalsLegend()
    {
        VehicleVitals Sign(UnitCondition condition, VitalsFaultKind? fault = null) =>
            new(condition, true, null, null, null, null, null, false,
                fault is { } kind ? [new("", "", kind)] : []);
        DrawVitalsRail(new(42, 501, 22, 4), Sign(UnitCondition.Intact), false);
        MapText(71, 507, "Целая", 13, Ink);
        DrawFaultBadge(new(155, 504), new(VitalsPart.Gun, VitalsFaultKind.Damaged));
        MapText(173, 507, "Повреждена", 13, Ink);
        DrawFaultBadge(new(296, 504), new(VitalsPart.Vehicle, VitalsFaultKind.Destroyed));
        MapText(314, 507, "Выведена", 13, Ink);
        DrawFaultBadge(new(418, 504), new(VitalsPart.Drive, VitalsFaultKind.Temporary));
        MapText(436, 507, "Временный отказ", 13, Ink);
        DrawVitalsRail(new(42, 519, 22, 4), Sign(UnitCondition.Unknown), false);
        MapText(71, 525, "Нет данных", 13, Ink);
        DrawFaultBadge(new(197, 522), new(VitalsPart.Module, VitalsFaultKind.Unavailable));
        MapText(215, 525, "Недоступно", 13, Ink);
        DrawFaultBadge(new(337, 522), new(VitalsPart.Hull, VitalsFaultKind.Destroyed));
        MapText(351, 525, "Узел разрушен", 13, Ink);
        MapText(458, 525, "арх — прошлое", 13, Ink);
        StockIcon(new(42, 532), Ink, false);
        MapText(55, 542, "Запас нагрузки", 13, Ink);
        BatteryIcon(new(194, 533), Ink, false, true);
        MapText(208, 542, "Вт·ч · к = тысяча", 13, Ink);
        MapText(365, 542, "0 ≠ урон · группа: таких/всего", 13, Ink);
    }
}
