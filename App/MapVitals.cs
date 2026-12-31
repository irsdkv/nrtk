using Godot;

namespace Nrtk;

public partial class Battle
{
    private readonly Dictionary<string, Rect2> mapVitalsRects = [];
    private readonly Dictionary<OverviewGroup, Rect2> groupVitalsRects = [];
    private Episode? mapVitalsEpisode;
    private string? mapVitalsActor;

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
            string tag = old ? "арх" : VitalsWords.Compact(reading.ShortFault, CurrentVitalsDrawing(row));
            float stock = ResourceWidth(reading.AmmoShort, reading.EnergyShort);
            float width = detailed ? Math.Max(32, Math.Max(stock, 24 + TextWidth(tag))) : 30;
            detailed &= width <= 60;
            int warnings = old ? 0 : (reading.EmptyAmmo ? 1 : 0) + (reading.EmptyEnergy ? 1 : 0);
            if (!detailed)
            {
                if (warnings > 0) tag = "";
                width = warnings > 0 ? 24 + warnings * 17 : Math.Min(60, Math.Max(30, 24 + TextWidth(tag)));
            }
            float height = detailed ? 23 : 10;
            Rect2? pick = row.Position is { } position ? new Rect2(MapPoint(position) - Vector2.One * 22, Vector2.One * 44) : null;
            if (!TryVitalsSpace(body, new(width, height), out var rect, pick, !detailed))
            {
                detailed = false;
                float compactWidth = old ? 24 + TextWidth("арх") : warnings > 0 ? 24 + warnings * 17 : 30;
                if (!TryVitalsSpace(body, new(compactWidth, 10), out rect, pick, true)) continue;
                tag = old ? "арх" : "";
            }
            mapCanvas.DrawRect(rect.Grow(1), new Color(AtlasUi.Ink, .85f));
            mapCanvas.DrawRect(rect, new Color(AtlasUi.White, .96f));
            var rail = new Rect2(rect.Position + new Vector2(2, 3),
                new(tag.Length == 0 && (detailed || warnings == 0) ? rect.Size.X - 4 : 18, 4));
            DrawVitalsRail(rail, reading, old);
            if (tag.Length > 0)
                mapCanvas.DrawString(AtlasUi.Bold, rect.Position + new Vector2(23, 8), tag,
                    fontSize: 10, modulate: old ? Muted : Ink);
            if (detailed) DrawResources(rect.Position + new Vector2(2, 19), reading);
            else if (!old) DrawDepletion(rect.Position + new Vector2(24, 8), reading.EmptyAmmo, reading.EmptyEnergy);
            labels.Add(rect.Grow(2));
            mapVitalsRects[row.Vehicle] = rect;
        }
        if (!HasOverviewGroups) return;
        foreach (var group in overviewGroups)
        {
            var known = roster.Where(r => group.Vehicles.Contains(r.Vehicle)).Select(Vitals).ToArray();
            if (known.Length == 0) continue;
            // One group cue means at least one known member has this condition.
            // It never totals unlike loads or invents a shared battery capacity.
            var worst = known.OrderBy(v => v.Condition == UnitCondition.Lost ? 0 :
                v.Condition == UnitCondition.Damaged ? 1 : v.Temporary ? 2 : v.Unavailable ? 3 :
                v.Condition == UnitCondition.Unknown ? 4 : 5).First();
            var body = new Rect2(group.At - Vector2.One * (group.Radius + 2), Vector2.One * (group.Radius + 2) * 2);
            bool ammo = known.Any(v => v.EmptyAmmo), energy = known.Any(v => v.EmptyEnergy);
            int warnings = (ammo ? 1 : 0) + (energy ? 1 : 0);
            if (!TryVitalsSpace(body, new(warnings > 0 ? 24 + warnings * 17 : 30, 10), out var rect, sides: true)) continue;
            mapCanvas.DrawRect(rect.Grow(1), new Color(AtlasUi.Ink, .85f));
            mapCanvas.DrawRect(rect, AtlasUi.White);
            DrawVitalsRail(new(rect.Position + new Vector2(2, 3), new(warnings > 0 ? 18 : 26, 4)), worst, false);
            DrawDepletion(rect.Position + new Vector2(24, 8), ammo, energy, true);
            labels.Add(rect.Grow(2));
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
        foreach (float y in new[] { body.End.Y + 4, body.Position.Y - size.Y - 4 })
        foreach (float shift in new[] { 0f, -size.X / 2, size.X / 2 })
            corners.Add(new(body.GetCenter().X - size.X / 2 + shift, y));
        if (sides)
            foreach (float x in new[] { body.End.X + 4, body.Position.X - size.X - 4 })
            foreach (float shift in new[] { 0f, -size.Y, size.Y })
                corners.Add(new(x, body.GetCenter().Y - size.Y / 2 + shift));
        foreach (var corner in corners)
        {
            float x = Mathf.Clamp(corner.X, MapBounds.Position.X + 3, MapBounds.End.X - size.X - 3);
            var candidate = new Rect2(new(x, corner.Y), size);
            // The invisible own pick target can exceed a far glyph. Exclude
            // that exact reservation while preserving the real painted body.
            if (!MapBounds.Encloses(candidate.Grow(2)) || body.Intersects(candidate.Grow(2)) ||
                labels.Any(r => r != pick && r.Intersects(candidate.Grow(2)))) continue;
            rect = candidate;
            return true;
        }
        rect = default;
        return false;
    }

    private void DrawVitalsRail(Rect2 rail, VehicleVitals reading, bool old)
    {
        Color tint = old ? Muted : reading.Condition is UnitCondition.Damaged or UnitCondition.Lost ? Red :
            reading.Temporary ? OutageBlue : reading.Unavailable ? ImpactOrange :
            reading.Condition == UnitCondition.Intact ? Teal : Muted;
        bool unknown = reading.Condition == UnitCondition.Unknown;
        if (unknown)
            for (float x = 0; x < rail.Size.X; x += 6)
                mapCanvas.DrawRect(new(rail.Position + new Vector2(x, 0), new(Math.Min(3, rail.Size.X - x), rail.Size.Y)), tint);
        else mapCanvas.DrawRect(rail, tint);
        var at = rail.GetCenter();
        mapCanvas.DrawRect(new(at - new Vector2(4, 3), new(8, 6)), AtlasUi.White);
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
            mapCanvas.DrawString(AtlasUi.Bold, at + new Vector2(-3, 4), reading.Unavailable ? "!" : "?", fontSize: 10, modulate: tint);
        else mapCanvas.DrawRect(new(at - new Vector2(4, 2), new(8, 4)), tint);
    }

    private static float ResourceTextWidth(string text) => AtlasUi.Bold.GetStringSize(text, fontSize: 11).X;
    private static float ResourceWidth(string ammo, string energy) => 26 + ResourceTextWidth(ammo) + ResourceTextWidth(energy);

    private void DrawResources(Vector2 at, VehicleVitals reading)
    {
        Color ammo = reading.EmptyAmmo ? Red : Ink, energy = reading.EmptyEnergy ? Red : Ink;
        StockIcon(at - new Vector2(0, 7), ammo, reading.HasPayload == false);
        mapCanvas.DrawString(AtlasUi.Bold, at + new Vector2(9, 0), reading.AmmoShort, fontSize: 11, modulate: ammo);
        at.X += 12 + ResourceTextWidth(reading.AmmoShort);
        BatteryIcon(at - new Vector2(0, 6), energy, reading.HasBattery == false, reading.EnergyUj > 0);
        mapCanvas.DrawString(AtlasUi.Bold, at + new Vector2(10, 0), reading.EnergyShort, fontSize: 11, modulate: energy);
    }

    private void DrawDepletion(Vector2 at, bool ammo, bool energy, bool group = false)
    {
        if (!ammo && !energy) return;
        // Exact zero only. The group exclamation means some member is empty.
        string mark = group ? "!" : "0";
        var box = new Rect2(at - new Vector2(0, 7), new((ammo && energy ? 2 : 1) * 17, 9));
        mapCanvas.DrawRect(box, AtlasUi.White);
        if (ammo)
        {
            StockIcon(at - new Vector2(0, 7), Red, false);
            mapCanvas.DrawString(AtlasUi.Bold, at + new Vector2(9, 0), mark, fontSize: 11, modulate: Red);
            at.X += 17;
        }
        if (energy)
        {
            BatteryIcon(at - new Vector2(0, 6), Red, false, false);
            mapCanvas.DrawString(AtlasUi.Bold, at + new Vector2(10, 0), mark, fontSize: 11, modulate: Red);
        }
    }

    private void StockIcon(Vector2 at, Color tint, bool absent)
    {
        for (int i = 0; i < 3; i++) mapCanvas.DrawLine(at + new Vector2(i * 2, 2), at + new Vector2(i * 2, 7), tint, 1);
        mapCanvas.DrawLine(at + new Vector2(0, 2), at + new Vector2(2, 0), tint, 1);
        if (absent) mapCanvas.DrawLine(at + new Vector2(-1, 8), at + new Vector2(6, 0), tint, 1);
    }

    private void BatteryIcon(Vector2 at, Color tint, bool absent, bool positive)
    {
        mapCanvas.DrawRect(new(at, new(7, 6)), tint, false);
        mapCanvas.DrawLine(at + new Vector2(8, 2), at + new Vector2(8, 4), tint, 1);
        if (absent) mapCanvas.DrawLine(at + new Vector2(-1, 7), at + new Vector2(8, -1), tint, 1);
        else if (positive) mapCanvas.DrawPolyline([at + new Vector2(4, 1), at + new Vector2(2, 3),
            at + new Vector2(5, 3), at + new Vector2(3, 5)], tint, 1, true);
    }

    private void DrawVitalsLegend()
    {
        VehicleVitals Sign(UnitCondition condition, VitalsFaultKind? fault = null) =>
            new(condition, true, null, null, null, null, null, false,
                fault is { } kind ? [new("", "", kind)] : []);
        DrawVitalsRail(new(42, 501, 22, 4), Sign(UnitCondition.Intact), false);
        MapText(71, 507, "Целая", 13, Ink);
        DrawVitalsRail(new(144, 501, 22, 4), Sign(UnitCondition.Damaged), false);
        MapText(173, 507, "Повреждена", 13, Ink);
        DrawVitalsRail(new(285, 501, 22, 4), Sign(UnitCondition.Lost), false);
        MapText(314, 507, "Выведена", 13, Ink);
        DrawVitalsRail(new(407, 501, 22, 4), Sign(UnitCondition.Intact, VitalsFaultKind.Temporary), false);
        MapText(436, 507, "Временный отказ", 13, Ink);
        DrawVitalsRail(new(42, 519, 22, 4), Sign(UnitCondition.Unknown), false);
        MapText(71, 525, "Нет данных", 13, Ink);
        DrawVitalsRail(new(186, 519, 22, 4), Sign(UnitCondition.Unknown, VitalsFaultKind.Unavailable), false);
        MapText(215, 525, "Недоступно", 13, Ink);
        MapText(356, 525, "арх — старый снимок", 13, Ink);
        StockIcon(new(42, 532), Ink, false);
        MapText(55, 542, "Запас нагрузки", 13, Ink);
        BatteryIcon(new(194, 533), Ink, false, true);
        MapText(208, 542, "Вт·ч · к = тысяча", 13, Ink);
        MapText(365, 542, "0 зарядов ≠ повреждение", 13, Ink);
    }
}
