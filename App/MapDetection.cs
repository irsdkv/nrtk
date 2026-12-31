using Godot;

namespace Nrtk;

public partial class Battle
{
    private enum DetectionMark { Fresh, Past, None, Unknown }
    private readonly Dictionary<string, Rect2> detectionRects = [];
    private readonly Dictionary<OverviewGroup, Rect2> groupDetectionRects = [];
    private Episode? detectionEpisode;
    private bool ResearchDetectionVisible => view == null && episode.PlayerSide == null;

    private static DetectionMark DetectionSign(OpponentDetection evidence) => evidence.Last == null
        ? evidence.CompleteHistory ? DetectionMark.None : DetectionMark.Unknown
        : evidence.Fresh ? DetectionMark.Fresh : DetectionMark.Past;

    private string ResearchDetectionLabel(string vehicle)
    {
        if (!ResearchDetectionVisible) return "";
        var evidence = episode.ResearchDetection(vehicle);
        return DetectionSign(evidence) switch
        {
            DetectionMark.Fresh => $"Обнаружена · {HudAge(evidence.Last!.SampleUs)} назад",
            DetectionMark.Past => $"Замечена ранее · {HudAge(evidence.Last!.SampleUs)} назад",
            DetectionMark.None => "Обнаружений нет",
            _ => evidence.CoverageSinceUs == 0 ? "История обнаружений неполна"
                : $"Нет данных до {MapTimestamp(evidence.CoverageSinceUs)}"
        };
    }

    private string ResearchDetectionDetail(string vehicle)
    {
        if (!ResearchDetectionVisible) return "";
        var evidence = episode.ResearchDetection(vehicle);
        string text = "Обнаружение противником · " + ResearchDetectionLabel(vehicle);
        if (evidence.Last is { } last)
        {
            string channel = last.Channel switch
            {
                SensorChannel.Visual => "видео", SensorChannel.Heat => "тепло", SensorChannel.Sound => "звук",
                SensorChannel.Vibration => "вибрация", SensorChannel.Radio => "радио",
                SensorChannel.Radar => "радар", SensorChannel.Lidar => "лидар", _ => "дальномер"
            };
            text += $"\nЗамер {MapTimestamp(last.SampleUs)} · обработка {MapTimestamp(last.ProcessedUs)} · " +
                $"{channel}, {(last.ByOperator ? "оператор" : "автоматический датчик")}.";
            text += "\n" + (last.TypeKnown ? "Тип определён" : "Тип не определён") + " · " +
                (last.AreaKnown ? "область положения получена" : last.BearingKnown ? "получено только направление" : "положение не определено") + ".";
        }
        else if (evidence.CompleteHistory)
            text += "\nС начала боя успешных обнаружений этой машины не записано.";
        if (!evidence.CompleteHistory)
            text += $"\nИстория до загрузки в {MapTimestamp(evidence.CoverageSinceUs)} и источники старых измерений в пути недоступны.";
        return text + "\nЯнтарный глаз — успешное обнаружение по замеру моложе 1 модельной секунды; глаз с часами — более старое." +
            "\nНепрерывная видимость и доставка донесения другим акторам не подразумеваются.";
    }

    private bool ResearchDetectionHit(string vehicle, Vector2 pointer) => ResearchDetectionVisible &&
        ReferenceEquals(detectionEpisode, episode) && TryMapUnitBounds(vehicle, out _) &&
        detectionRects.TryGetValue(vehicle, out var rect) && rect.HasPoint(pointer);

    private string ResearchDetectionMapHint(string vehicle)
    {
        if (!ResearchDetectionVisible) return "";
        var evidence = episode.ResearchDetection(vehicle);
        return "Обнаружение противником · " + ResearchDetectionLabel(vehicle) +
            (evidence.Last is { } last ? $"\nЗамер {MapTimestamp(last.SampleUs)} · подробнее в карточке."
                : "\nПодробнее — карточка машины.");
    }

    private void DrawResearchDetection()
    {
        detectionRects.Clear();
        groupDetectionRects.Clear();
        detectionEpisode = episode;
        if (!ResearchDetectionVisible) return;
        foreach (var row in roster.OrderByDescending(row => row.Vehicle == Selected.Vehicle))
        {
            if (!TryMapUnitBounds(row.Vehicle, out var body) || row.Position is not { } position) continue;
            var sign = DetectionSign(episode.ResearchDetection(row.Vehicle));
            var pick = new Rect2(MapPoint(position) - Vector2.One * 22, Vector2.One * 44);
            if (TryDetectionPlaque(body, sign, "", out var rect, pick)) detectionRects[row.Vehicle] = rect;
        }
        if (!HasOverviewGroups) return;
        foreach (var group in overviewGroups)
        {
            var signs = group.Vehicles.Select(id => DetectionSign(episode.ResearchDetection(id))).ToArray();
            int fresh = signs.Count(sign => sign == DetectionMark.Fresh);
            // A group is a count of actual members, never one fused contact.
            var sign = fresh > 0 ? DetectionMark.Fresh : signs.Contains(DetectionMark.Unknown) ? DetectionMark.Unknown :
                signs.Contains(DetectionMark.Past) ? DetectionMark.Past : DetectionMark.None;
            var body = new Rect2(group.At - Vector2.One * (group.Radius + 2), Vector2.One * (group.Radius + 2) * 2);
            string tag = $"{fresh}/{signs.Length}" + (signs.Contains(DetectionMark.Unknown) ? "?" : "");
            if (TryDetectionPlaque(body, sign, tag, out var rect)) groupDetectionRects[group] = rect;
        }
    }

    private bool TryDetectionPlaque(Rect2 body, DetectionMark sign, string tag, out Rect2 rect, Rect2? ownPick = null)
    {
        float width = tag.Length == 0 ? 18 : 24 + AtlasUi.Bold.GetStringSize(tag, fontSize: 11).X;
        if (!TryDetectionSpace(body, new(width, 18), out rect, ownPick)) return false;
        Color ink = sign == DetectionMark.Fresh ? Ink : new("485453");
        if (tag.Length == 0) DrawDetectionTile(rect, sign);
        else
        {
            mapCanvas.DrawRect(rect.Grow(1), Ink);
            mapCanvas.DrawRect(rect, sign == DetectionMark.Fresh ? new Color("ffc654") : AtlasUi.White);
            DrawDetectionEye(rect.Position + new Vector2(9, 9), sign, ink);
            mapCanvas.DrawString(AtlasUi.Bold, rect.Position + new Vector2(21, 13), tag, fontSize: 11, modulate: ink);
        }
        labels.Add(rect.Grow(2));
        return true;
    }

    private bool TryDetectionSpace(Rect2 fullBody, Vector2 size, out Rect2 rect, Rect2? ownPick = null)
    {
        var body = fullBody.Intersection(MapBounds);
        // The own invisible pick surround is not paint. Actual bounds and all
        // other reservations remain excluded, including vitals and fixed tools.
        foreach (float gap in new[] { 2f, 10f })
        {
            Vector2[] places = [new(body.End.X + gap, body.Position.Y - size.Y / 2),
                new(body.Position.X - size.X - gap, body.Position.Y - size.Y / 2),
                new(body.End.X - size.X, body.Position.Y - size.Y - gap),
                new(body.Position.X, body.Position.Y - size.Y - gap),
                new(body.End.X + gap, body.GetCenter().Y - size.Y / 2),
                new(body.Position.X - size.X - gap, body.GetCenter().Y - size.Y / 2),
                new(body.End.X - size.X, body.End.Y + gap), new(body.Position.X, body.End.Y + gap)];
            foreach (var at in places)
            {
                var clamped = new Vector2(Math.Clamp(at.X, 2, Math.Max(2, MapBounds.Size.X - size.X - 2)),
                    Math.Clamp(at.Y, 2, Math.Max(2, MapBounds.Size.Y - size.Y - 2)));
                rect = new(clamped, size);
                var space = rect.Grow(2);
                if (MapBounds.Encloses(space) && !body.Intersects(space) &&
                    !labels.Any(label => label != ownPick && label.Intersects(space))) return true;
            }
        }
        rect = default;
        return false;
    }

    private void DrawDetectionEye(Vector2 at, DetectionMark sign, Color tint)
    {
        mapCanvas.DrawPolyline([at + new Vector2(-6, 0), at + new Vector2(-3, -3), at + new Vector2(3, -3),
            at + new Vector2(6, 0), at + new Vector2(3, 3), at + new Vector2(-3, 3), at + new Vector2(-6, 0)], tint, 1.2f, true);
        if (sign == DetectionMark.Fresh) mapCanvas.DrawCircle(at, 2, tint, true, -1, true);
        else if (sign == DetectionMark.Past)
        {
            mapCanvas.DrawCircle(at, 1.8f, tint, false, 1, true);
            var clock = at + new Vector2(4, 4);
            mapCanvas.DrawCircle(clock, 3.8f, AtlasUi.White, true, -1, true);
            mapCanvas.DrawCircle(clock, 3, tint, false, 1, true);
            mapCanvas.DrawPolyline([clock + new Vector2(0, -2), clock, clock + new Vector2(2, 0)], tint, 1, true);
        }
        else if (sign == DetectionMark.None) mapCanvas.DrawLine(at + new Vector2(-6, 5), at + new Vector2(6, -5), tint, 1.6f, true);
        else mapCanvas.DrawString(AtlasUi.Bold, at + new Vector2(-3, 4), "?", fontSize: 10, modulate: tint);
    }

    private void DrawDetectionTile(Rect2 rect, DetectionMark sign)
    {
        mapCanvas.DrawRect(rect.Grow(1), Ink);
        mapCanvas.DrawRect(rect, sign == DetectionMark.Fresh ? new Color("ffc654") : AtlasUi.White);
        DrawDetectionEye(rect.Position + new Vector2(9, 9), sign, sign == DetectionMark.Fresh ? Ink : new("485453"));
    }

    private string GroupResearchDetectionHover(Vector2 pointer)
    {
        if (!ResearchDetectionVisible || !HasOverviewGroups || !ReferenceEquals(detectionEpisode, episode)) return "";
        var group = overviewGroups.FirstOrDefault(group => group.Hit(pointer) ||
            groupDetectionRects.TryGetValue(group, out var rect) && rect.HasPoint(pointer));
        if (group == null) return "";
        var evidence = group.Vehicles.Select(id => (Vehicle: id, Sign: DetectionSign(episode.ResearchDetection(id)))).ToArray();
        int Count(DetectionMark sign) => evidence.Count(item => item.Sign == sign);
        string text = $"\nЗа последнюю секунду противником обнаружено {Count(DetectionMark.Fresh)}/{evidence.Length} машин." +
            $"\nРанее: {Count(DetectionMark.Past)} · без обнаружений: {Count(DetectionMark.None)} · нет истории: {Count(DetectionMark.Unknown)}.";
        foreach (var item in evidence.Take(8)) text += $"\n{item.Vehicle} · {ResearchDetectionLabel(item.Vehicle)}";
        if (evidence.Length > 8) text += $"\nЕщё {evidence.Length - 8} · приблизьте группу для отдельных знаков.";
        return text + "\nДоля у глаза — машины с замером <1 с / все в группе.";
    }

    private string ResearchDetectionOutsideHover(Vector2 pointer)
    {
        if (!ResearchDetectionVisible) return "";
        foreach (var item in detectionRects)
            if (ResearchDetectionHit(item.Key, pointer)) return item.Key + "\n" + ResearchDetectionMapHint(item.Key);
        return GroupResearchDetectionHover(pointer);
    }

    private void DrawResearchDetectionLegend()
    {
        if (!ResearchDetectionVisible) return;
        MapText(240, 446, "Обнаружение противником", 12, Ink, true);
        (int X, DetectionMark Sign, string Text)[] signs = [(42, DetectionMark.Fresh, "замер <1 с"),
            (166, DetectionMark.Past, "ранее"), (260, DetectionMark.None, "не было"),
            (364, DetectionMark.Unknown, "нет истории")];
        foreach (var item in signs)
        {
            DrawDetectionTile(new(item.X, 454, 18, 18), item.Sign);
            MapText(item.X + 23, 467, item.Text, 11, Ink);
        }
        MapText(487, 467, "группа 1/3", 10, Ink);
    }
}
