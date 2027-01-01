using Godot;

namespace Nrtk;

public partial class Battle
{
    // Relief labels keep a nominal raster space; the live viewport can be rectangular.
    private const int MapSize = 600;
    private static readonly Color Bronze = new("794b0a"), Parchment = new("f3eedc");
    private Relief relief = null!;
    private Control mapCanvas = null!, mapTools = null!, mapFrame = null!;
    private bool showGrid, showTask = true, showCallsigns = true, contours, legend, layersOpen;
    private Button grid = null!, tasks = null!, callsigns = null!, shapes = null!, legendButton = null!;
    private Button zoomOut = null!, zoomIn = null!, wholeMap = null!, layerButton = null!, reserveMap = null!;
    private float zoom = 1, targetZoom = 1;
    private Vector2 offset, targetOffset;
    private readonly List<(Rect2 Box, string Text, int Size)> mapNotes = [];
    private Vector2? mapPress;
    private bool mapDragged, initialCamera;
    private long lastMapGesture;
    private const string MapGestureId = "_nrtk_map_gesture_id";
    private Vector2 Origin => mapFrame.Position;
    private Rect2 MapBounds => new(Vector2.Zero, mapCanvas.Size);
    private float BaseScale => Math.Min(mapCanvas.Size.X / (float)episode.Terrain.Width,
        mapCanvas.Size.Y / (float)episode.Terrain.Height);
    private float ScaleM => zoom * BaseScale;
    private float MaxZoom => Math.Max(1, 80 / BaseScale);
    private MapPlane Plane => new(mapCanvas, episode.Terrain, ScaleM, offset);
    private Vector2 MapPoint(Point p) => Plane.At(p);
    private Vector2 Pixel(Point p) => Origin + MapPoint(p);
    private Point Coordinates(Vector2 position)
    {
        Vector2 local = (position - Origin + offset) / ScaleM;
        return new(local.X, local.Y);
    }

    private sealed partial class BattleMapCanvas : Control
    {
        public Action<double>? Advance { get; init; }
        public Func<Vector2, string>? Hint { get; init; }
        public override string _GetTooltip(Vector2 atPosition) => Hint?.Invoke(atPosition) ?? "";
        public override void _Process(double delta) => Advance?.Invoke(delta);
        public override void _EnterTree() => GetWindow().WindowInput += IdentifyGesture;
        public override void _ExitTree() => GetWindow().WindowInput -= IdentifyGesture;

        private static void IdentifyGesture(InputEvent input)
        {
            // Godot 4.8 dispatches each original gesture twice. GUI-local event
            // copies preserve metadata, so identify the original before copying.
            if (input is InputEventGesture && !input.HasMeta(MapGestureId))
                input.SetMeta(MapGestureId, unchecked((long)input.GetInstanceId()));
        }
    }

    private void MapControls()
    {
        mapFrame = AtlasUi.Place(this, new Control
        {
            Name = "BattleMap", MouseFilter = MouseFilterEnum.Ignore, ClipContents = true
        }, 20, 142, MapSize, MapSize);
        MoveChild(mapFrame, 0); // Keep notifications above the map.
        mapCanvas = AtlasUi.Place(mapFrame, new BattleMapCanvas
        {
            MouseFilter = MouseFilterEnum.Pass, Advance = AdvanceMapCamera,
            Hint = point => _GetTooltip(point + Origin), Theme = GD.Load<Theme>("res://MapTooltips.tres")
        }, 0, 0, MapSize, MapSize);
        mapCanvas.GuiInput += MapCameraInput;
        mapCanvas.Draw += () =>
        {
            if (!HasSession || sheet != null) return;
            DrawMap(view);
            mapSignals.Read(episode, view);
            if (view == null) DrawWorld(machines);
            else DrawEstimates(view);
            DrawMapOverview();
            DrawModelTeamPins();
            DrawMapActionSignals();
            DrawResearchDetection();
            DrawInstructionPoint();
            DrawOverviewLeaders();
            DrawCaptions(mapCanvas, labels, captions, mapDraftCovered,
                MapIndicatorBounds().Concat(overviewGroups.Select(group => group.Bounds)));
            DrawTerrainLabels();
            DrawMapForeground();
            if (legend) DrawLegend();
        };
        mapTools = AtlasUi.Place(mapFrame, new Control
        {
            Name = "MapTools", MouseFilter = MouseFilterEnum.Ignore
        }, 0, 0, MapSize, MapSize);
        mapTools.Draw += DrawMapTools;
        Button Tool(string name, string text, Action action, string help, int width = 84)
        {
            var button = AtlasUi.Place(mapTools, AtlasUi.ActionButton(text, action, AtlasUi.White, Ink), 0, 0, width, 32);
            button.Name = name;
            button.AddThemeFontSizeOverride("font_size", 13);
            button.TooltipText = help;
            return button;
        }
        zoomOut = Tool("MapZoomOut", "−", () => Magnify(.8f, MapBounds.GetCenter()), "Отдалить · колесо вниз", 36);
        zoomIn = Tool("MapZoomIn", "+", () => Magnify(1.25f, MapBounds.GetCenter()), "Приблизить · колесо вверх", 36);
        wholeMap = Tool("MapOverview", "Вся карта", ResetMap, "Показать всю карту. Перемещение — перетащите карту мышью.", 96);
        layerButton = Tool("MapLayers", "Слои", () => { layersOpen = !layersOpen; if (layersOpen) legend = false; RefreshControls(); }, "Сетка, задача, габариты и условные знаки", 76);
        grid = Tool("MapGrid", "Сетка", () => { showGrid = !showGrid; RefreshControls(); }, "A1 — юго-запад. Буквы — на восток, числа — на север. Шаг постоянный; координаты в метрах доступны при наведении.", 124);
        tasks = Tool("MapTasks", "Задача", () => { showTask = !showTask; RefreshControls(); }, "Известные ориентиры и маршруты", 124);
        callsigns = Tool("MapCallsigns", "Позывные · F6", ToggleCallsigns, "Показать или скрыть подписи машин · F6", 124);
        shapes = Tool("MapBounds", "Габариты", () => { contours = !contours; RefreshControls(); }, "Расчётные габариты вместо моделей · K", 124);
        legendButton = Tool("MapLegend", "Легенда", () => { legend = !legend; if (legend) layersOpen = false; RefreshControls(); }, "Условные знаки · Esc закрывает", 124);
        reserveMap = Tool("MapReserve", "Резерв", ShowReserve, "Запасы, заявки, поставки и работы · Пауза · R", 82);
        LayoutMapTools();
    }

    private void SetMapRect(Rect2 rect)
    {
        Vector2 center = (MapBounds.GetCenter() + offset) / ScaleM;
        mapFrame.Position = rect.Position;
        mapFrame.Size = mapCanvas.Size = mapTools.Size = rect.Size;
        offset = ClampMapOffset(center * ScaleM - MapBounds.GetCenter(), zoom);
        targetZoom = zoom;
        targetOffset = offset;
        LayoutMapTools();
        mapCanvas.QueueRedraw();
    }

    private void LayoutMapTools()
    {
        float width = mapCanvas.Size.X, height = mapCanvas.Size.Y;
        zoomOut.Position = new(width - 180, height - 44);
        wholeMap.Position = new(width - 142, height - 44);
        zoomIn.Position = new(width - 44, height - 44);
        layerButton.Position = new(12, 12);
        grid.Position = new(12, 50);
        tasks.Position = new(12, 84);
        callsigns.Position = new(12, 118);
        shapes.Position = new(12, 152);
        legendButton.Position = new(12, 186);
        reserveMap.Position = new(12, height - 44);
        mapTools.QueueRedraw();
    }

    private static double ScaleDistance(float scale)
    {
        double unit = Math.Pow(10, Math.Floor(Math.Log10(90 / scale)));
        return new[] { 5d, 2, 1 }.Select(n => n * unit).First(n => n * scale <= 90);
    }

    private void DrawMapTools()
    {
        if (!HasSession) return;
        float width = mapCanvas.Size.X, height = mapCanvas.Size.Y;
        mapTools.DrawRect(new Rect2(width - 48, 8, 40, 52), new Color("fffdf4e8"));
        var north = new Vector2(width - 28, 31);
        mapTools.DrawString(AtlasUi.Bold, north + new Vector2(-5, -11), "С", fontSize: 12, modulate: Ink);
        mapTools.DrawColoredPolygon([north + new Vector2(0,-6), north + new Vector2(-8,20),
            north + new Vector2(0,14), north + new Vector2(8,20)], Ink);
        mapTools.DrawColoredPolygon([north + new Vector2(0,0), north + new Vector2(0,12), north + new Vector2(5,16)], AtlasUi.Paper);
        double distance = ScaleDistance(ScaleM);
        float bar = (float)distance * ScaleM;
        var box = new Rect2(106, height - 42, bar + 71, 28);
        mapTools.DrawRect(box, new Color("fffdf4ed"));
        mapTools.DrawRect(new Rect2(115, height - 28, bar, 5), Ink);
        mapTools.DrawRect(new Rect2(115 + bar / 2, height - 27, bar / 2 - 1, 3), Colors.White);
        mapTools.DrawString(AtlasUi.Body, new(122 + bar, height - 23), $"{distance:0.##} м", fontSize: 12, modulate: Ink);
        if (layersOpen)
        {
            mapTools.DrawRect(new Rect2(8, 46, 132, view == null ? 176 : 142), AtlasUi.Paper);
            mapTools.DrawRect(new Rect2(8, 46, 132, view == null ? 176 : 142), Rule, false);
        }
    }

    private void ToggleCallsigns()
    {
        showCallsigns = !showCallsigns;
        RefreshControls();
    }

    private void RefreshLayers()
    {
        static void Toggle(Button button, bool active) =>
            AtlasUi.Paint(button, active ? AtlasUi.Deep : AtlasUi.White, active ? AtlasUi.White : Ink);
        Toggle(grid, showGrid);
        Toggle(tasks, showTask);
        Toggle(callsigns, showCallsigns);
        grid.Visible = tasks.Visible = callsigns.Visible = legendButton.Visible = layersOpen;
        shapes.Visible = layersOpen && view == null;
        legendButton.Position = new(12, view == null ? 186 : 152);
        Toggle(shapes, contours);
        Toggle(legendButton, legend);
        Toggle(layerButton, layersOpen);
        mapTools.QueueRedraw();
    }

    private Vector2 ClampMapOffset(Vector2 value, float magnification)
    {
        Vector2 extent = new Vector2((float)episode.Terrain.Width, (float)episode.Terrain.Height) * BaseScale * magnification;
        static float Axis(float at, float content, float viewport) => content <= viewport
            ? (content - viewport) / 2 : Math.Clamp(at, 0, content - viewport);
        return new(Axis(value.X, extent.X, mapCanvas.Size.X), Axis(value.Y, extent.Y, mapCanvas.Size.Y));
    }

    private void ResetMap()
    {
        initialCamera = true;
        targetZoom = 1;
        targetOffset = ClampMapOffset(Vector2.Zero, targetZoom);
        mapPress = null;
    }

    private void FrameKnownBattle()
    {
        // The roster and goal already obey the selected perspective's knowledge boundary.
        var points = roster.Select(r => r.Position).OfType<Point>().Where(episode.Terrain.Contains).ToList();
        initialCamera = true;
        // No fix yet: show the entire ground so the first authorized report stays in view.
        // A scenario deployment is not an actor-facing position measurement.
        if (points.Count == 0)
        {
            zoom = targetZoom = 1;
            offset = targetOffset = ClampMapOffset(Vector2.Zero, zoom);
            return;
        }
        var zones = view == null ? WorldZones(episode) : view.Objective is { } goal ? KnownZones(goal) : [];
        foreach (var zone in zones)
        {
            points.Add(new(Math.Max(0, zone.Center.X - zone.Radius), Math.Max(0, zone.Center.Y - zone.Radius)));
            points.Add(new(Math.Min(episode.Terrain.Width, zone.Center.X + zone.Radius),
                Math.Min(episode.Terrain.Height, zone.Center.Y + zone.Radius)));
        }
        double minX = points.Min(p => p.X), maxX = points.Max(p => p.X);
        double minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
        double margin = Math.Max(12, Math.Max(maxX - minX, maxY - minY) * .16);
        float fit = Math.Min(mapCanvas.Size.X / (float)(maxX - minX + margin * 2),
            mapCanvas.Size.Y / (float)(maxY - minY + margin * 2));
        zoom = targetZoom = Math.Clamp(fit / BaseScale, 1, 2.5f);
        offset = targetOffset = ClampMapOffset(new Vector2((float)((minX + maxX) / 2),
            (float)((minY + maxY) / 2)) * ScaleM - MapBounds.GetCenter(), zoom);
    }

    private void AdvanceMapCamera(double delta)
    {
        if (!HasSession || !mapCanvas.IsVisibleInTree()) return;
        if (!initialCamera)
        {
            FrameKnownBattle();
            mapCanvas.QueueRedraw();
            mapTools.QueueRedraw();
        }
        if (Math.Abs(zoom - targetZoom) < .0001f && offset.DistanceSquaredTo(targetOffset) < .01f) return;
        float amount = 1 - MathF.Exp(-20 * (float)delta);
        zoom = Mathf.Lerp(zoom, targetZoom, amount);
        offset = ClampMapOffset(offset.Lerp(targetOffset, amount), zoom);
        if (Math.Abs(zoom - targetZoom) < .0001f && offset.DistanceSquaredTo(targetOffset) < .01f)
            (zoom, offset) = (targetZoom, targetOffset);
        mapCanvas.QueueRedraw();
        mapTools.QueueRedraw();
    }

    private void Magnify(float factor, Vector2 anchor)
    {
        float next = Mathf.Clamp(targetZoom * factor, 1, MaxZoom);
        targetOffset = ClampMapOffset((anchor + offset) * (next / zoom) - anchor, next);
        targetZoom = next;
        initialCamera = true;
    }

    private void Pan(Vector2 delta)
    {
        initialCamera = true;
        offset = ClampMapOffset(offset - delta, zoom);
        targetZoom = zoom;
        targetOffset = offset;
        mapCanvas.QueueRedraw();
        mapTools.QueueRedraw();
    }

    private bool MapInputAvailable => HasSession && mapCanvas != null && mapCanvas.IsVisibleInTree() &&
        home?.Visible != true && sheet == null && workshop?.Visible != true && diagnostics == null && !legend;

    // This childless canvas receives only bare-map GUI input. Controls above it
    // bubble to Battle, not sideways through the camera handler.
    private void MapCameraInput(InputEvent input)
    {
        if (!MapInputAvailable) return;
        Vector2 anchor;
        float factor;
        switch (input)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel:
                anchor = wheel.Position;
                float amount = wheel.Factor > 0 ? wheel.Factor : 1;
                factor = MathF.Pow(1.25f, wheel.ButtonIndex == MouseButton.WheelUp ? amount : -amount);
                break;
            case InputEventMagnifyGesture pinch when pinch.Factor > 0:
                anchor = pinch.Position;
                factor = pinch.Factor;
                break;
            case InputEventPanGesture scroll when Math.Abs(scroll.Delta.Y) > Math.Abs(scroll.Delta.X):
                anchor = scroll.Position;
                // macOS reports precise trackpad scrolling in pixels. A short
                // 32-pixel stroke has the same scale change as one wheel notch.
                factor = MathF.Pow(1.25f, -scroll.Delta.Y / 32);
                break;
            default: return;
        }
        if (!MapBounds.HasPoint(anchor) || layersOpen &&
            new Rect2(8, 46, 132, view == null ? 142 : 108).HasPoint(anchor)) return;
        if (input is InputEventGesture)
        {
            long id = input.GetMeta(MapGestureId, unchecked((long)input.GetInstanceId())).AsInt64();
            if (id == lastMapGesture) { mapCanvas.AcceptEvent(); return; }
            lastMapGesture = id;
        }
        Magnify(factor, anchor);
        mapCanvas.AcceptEvent();
    }

    private void MapInput(InputEvent input)
    {
        if (!HasSession || !mapCanvas.IsVisibleInTree()) return;
        if (legend) { AcceptEvent(); return; }
        if (input is InputEventMouseMotion motion && mapPress is { } pressed &&
            (motion.ButtonMask & (MouseButtonMask.Left | MouseButtonMask.Middle)) != 0)
        {
            if (!mapDragged && motion.Position.DistanceTo(pressed) >= 6) mapDragged = true;
            if (mapDragged) Pan(motion.Relative);
            AcceptEvent();
            return;
        }
        if (input is not InputEventMouseButton click) return;
        bool inside = MapBounds.HasPoint(click.Position - Origin);
        if (click.ButtonIndex is not (MouseButton.Left or MouseButton.Middle)) return;
        if (click.Pressed)
        {
            if (!inside) return;
            mapPress = click.Position;
            mapDragged = false;
            if (GetViewport().GuiGetFocusOwner() is RichTextLabel text) text.ReleaseFocus();
            AcceptEvent();
            return;
        }
        if (mapPress == null) return;
        bool select = inside && !mapDragged && click.ButtonIndex == MouseButton.Left;
        mapPress = null;
        if (select)
        {
            if (TryPickInstructionPoint(Coordinates(click.Position))) { AcceptEvent(); return; }
            if (TryFrameVitalsGroup(click.Position - Origin)) { AcceptEvent(); return; }
            float distance = float.PositiveInfinity;
            int nearest = -1;
            for (int i = 0; i < roster.Length; i++)
            {
                if (roster[i].Position is not { } p ||
                    !MapUnitHit(roster[i], click.Position - Origin, 30) && !MapVitalsHit(roster[i], click.Position - Origin)) continue;
                float gap = MapVitalsHit(roster[i], click.Position - Origin) ? -1 : click.Position.DistanceTo(Pixel(p));
                if (gap < distance) (distance, nearest) = (gap, i);
            }
            if (nearest >= 0) Select(nearest);
            else if (!TryFrameOverviewGroup(click.Position - Origin)) TryPrepareMapDraft(click.Position);
        }
        AcceptEvent();
    }

    public override string _GetTooltip(Vector2 atPosition)
    {
        if (legend || !HasSession || mapCanvas == null || !mapCanvas.IsVisibleInTree() ||
            !MapBounds.HasPoint(atPosition - Origin)) return "";
        var pointer = atPosition - Origin;
        var badge = roster.FirstOrDefault(row => MapVitalsHit(row, pointer) || ResearchDetectionHit(row.Vehicle, pointer));
        if (badge != null) return MachineVitalsHint(badge);
        string contact = MapContactHint(pointer);
        if (contact != "") return contact;
        var body = roster.Where(row => MapUnitHit(row, pointer, 18))
            .OrderBy(row => row.Vehicle != Selected.Vehicle).FirstOrDefault();
        string machine = body == null ? "" : MachineVitalsHint(body);
        string group = GroupVitalsHover(pointer);
        if (view == null && machine != "") return machine;
        Point p = Coordinates(atPosition);
        Terrain ground = episode.Terrain;
        if (!ground.Contains(p)) return machine != "" ? machine : group;
        string surface = ground.SurfaceAt(p) switch
        {
            SurfaceKind.Forest => "Лес", SurfaceKind.Water => "Вода",
            SurfaceKind.Gap => "Провал", SurfaceKind.Road => "Дорога",
            SurfaceKind.Rough => "Тяжёлый грунт", _ => "Грунт"
        };
        string info = $"{GameGrid.For(ground).At(p)!.Address}   ·   {surface}   ·   X {p.X:0.0}   Y {p.Y:0.0}   Z {ground.HeightAt(p):0.0} м";
        var landmark = ground.Landmarks.FirstOrDefault(l => p.DistanceTo(l.Body.Center) <= l.Body.Radius);
        if (landmark != null) info += $"\n{landmark.Id}   ·   радиус {landmark.Body.Radius:0.#} м   ·   высота {landmark.Body.Height:0.#} м";
        // Native tooltips can stay open while the simulation advances.
        string details = "";
        if (machine != "") info = machine;
        if (view == null)
        {
            foreach (var (part, label) in DetachedLabels())
                if (p.DistanceTo(part.Body.Center) <= Math.Max(part.Body.Radius, 10 / ScaleM))
                    details += $"\n{label} · {PositionText(part.Body.Center)}";
            if (details != "") info += $"\nСостояние на {MapTimestamp(episode.NowUs)}";
        }
        if (group != "") return group + details;
        if (machine == "" && details == "" && labels.Any(rect => rect.HasPoint(pointer))) return "";
        return info + details;
    }

    private static string MapTimestamp(long us) => us < 60_000_000 ? Seconds(us) : AtlasUi.ElapsedClock(us);

    private static string ArchiveHint(Vector2 cursor, IEnumerable<(Vector2 At, string Text)> archive, bool result = false,
        int limit = 8)
    {
        var hits = archive.Where(mark => mark.At.DistanceTo(cursor) <= 13)
            .OrderBy(mark => mark.At.DistanceTo(cursor)).ToList();
        var lines = hits.Take(limit).Select(mark => mark.Text).ToList();
        if (hits.Count > limit)
            lines.Add($"Ещё оценок · {hits.Count - limit}. Подробности — " +
                (result ? "«К карте» → «Сообщения»" : "«Сообщения»"));
        return string.Join("\n", lines);
    }

    private static readonly string[] Directions = ["В", "ЮВ", "Ю", "ЮЗ", "З", "СЗ", "С", "СВ"];

    private static (string Label, string Detail) RadioSignal(Observation observation) => observation.Type switch
    {
        "Передача данных" => ("Радиопередача", "Приёмник обнаружил передачу данных."),
        "Измерительное излучение" => ("Излучение датчика", "Обнаружено излучение активного датчика."),
        null => ("Радиосигнал", "Обнаружен радиосигнал неизвестного типа."),
        var type => (type, type)
    };

    private static string RadioSummary(Observation observation)
    {
        string signal = RadioSignal(observation).Label;
        if (observation.Area != null) return $"{signal} · оценка района · сторона неизвестна";
        if (observation.Sector is int sector) return $"{signal} · сектор {Directions[sector]} · сторона неизвестна";
        return $"{signal} · сторона и место неизвестны";
    }

    private string Report(Observation observation, bool logged = false, string? position = null)
    {
        string channel = observation.Channel switch
        {
            SensorChannel.Visual => "Камера", SensorChannel.Sound => "Звук",
            SensorChannel.Heat => "Тепло", SensorChannel.Vibration => "Вибрация",
            SensorChannel.Radio => "Радио", SensorChannel.Radar => "Радар",
            SensorChannel.Rangefinder => "Дальномер", SensorChannel.Lidar => "Лидар",
            _ => throw new InvalidOperationException()
        };
        if (!string.IsNullOrWhiteSpace(observation.Part))
            channel += observation.Channel == SensorChannel.Radio
                ? $" · приёмник «{observation.Part}»" : $" «{observation.Part}»";
        string source = observation.ByOperator ? "оператор" : "прибор";
        string location = observation.Area is { } c
            ? $"X {Measure(c.Estimate.X)}  Y {Measure(c.Estimate.Y)}{HeightText(c.AltitudeM)} ±{Measure(c.ErrorM)} м"
            : observation.Sector is int sector ? $"сектор {Directions[sector]}" : "место неизвестно";
        string when = logged ? $"замер {At(observation.SampleUs)}" : $"{Age(observation.SampleUs)} назад";
        string header = position == null ? $"№{observation.Measurement + 1} · {channel} · {source} · {when}" :
            $"{position} · {channel} · {source} · замер №{observation.Measurement + 1} в {At(observation.SampleUs)}";
        if (observation.Channel == SensorChannel.Radio)
        {
            // The stream identifies the receiver. It does not identify the transmitter.
            string fix = observation.Area != null ? $"Оценка положения · {location}" :
                observation.Sector != null ? $"Направление · {location}. Дальность неизвестна." :
                "Направление и место не определены.";
            return $"{header}\n{RadioSignal(observation).Detail}\nПередатчик и его сторона неизвестны.\n{fix}";
        }
        string kind = observation.Type ?? (observation.Environmental ? "Среда · тип неизвестен" : "Тип неизвестен");
        return $"{header}\n{kind} · {location}";
    }

    private void MapText(float x, float y, string text, int size, Color color, bool strong = false) =>
        mapCanvas.DrawString(strong ? AtlasUi.Bold : AtlasUi.Body, new(x, y), text, fontSize: size, modulate: color);

    private void DrawMap(ActorView? view)
    {
        var ground = episode.Terrain;
        BeginMapPicks();
        BuildMapOverview();
        labels.Clear();
        captions.Clear();
        mapNotes.Clear();
        mapDraftCovered.Clear();
        mapDraftTransform = (ScaleM, offset, mapCanvas.Size);
        labels.Add(MapHeadingBounds);
        labels.Add(new Rect2(8, 8, layersOpen ? 132 : 84, layersOpen ? view == null ? 216 : 182 : 40));
        labels.Add(new Rect2(MapBounds.Size.X - 48, 8, 40, 52));
        labels.Add(new Rect2(8, MapBounds.Size.Y - 48, 270, 42));
        labels.Add(new Rect2(MapBounds.Size.X - 184, MapBounds.Size.Y - 48, 176, 42));
        mapDraftCovered.AddRange(labels);
        if (CanPrepareMapDraft) MapNote("Щёлкните свободное место: черновик пути");
        mapCanvas.DrawRect(MapBounds, new Color("e9e3cf"));
        Vector2 groundSize = new Vector2((float)ground.Width, (float)ground.Height) * ScaleM;
        mapCanvas.DrawTextureRect(relief.Texture, new Rect2(-offset, groundSize), false);
        Relief.DrawDetail(mapCanvas, ground, ScaleM, offset);
        mapCanvas.DrawRect(MapBounds, new Color("898571"), false);
        foreach (var row in roster)
            if (!OverviewGrouped(row.Vehicle) && row.Position is { } position && ground.Contains(position))
                labels.Add(new Rect2(MapPoint(position) - Vector2.One * 22, Vector2.One * 44));
        if (showGrid) Plane.DrawGrid(labels);

        if (showTask)
        {
            var zones = view == null ? WorldZones(episode) :
                view.Objective is { } goal ? KnownZones(goal) : [];
            foreach (var zone in zones)
                Caption(DrawZone(Plane, zone, labels), zone.Text, zone.Tint, 2);
            if (view == null && WorldCarrier() is { } carrier) DrawPennant(Plane, carrier, labels);
        }

        if (view == null)
        {
            var sky = episode.Scenario.Environment.At(episode.NowUs);
            string ceiling = sky.Clouds > 0 ? $" от {sky.CloudBaseM:0.#} м" : "";
            MapNote($"Свет {sky.Daylight:0%}  ·  Туман {sky.Fog:0%}  ·  Облака {sky.Clouds:0%}{ceiling}");
        }
        DrawPublications();
        if (!showTask) return;
        foreach (var row in roster)
        {
            if (view == null && row != Selected) continue;
            if (row.Guidance is { } route && ground.Contains(route))
            {
                bool old = row.Sample is { } sample && Stale(sample.SampleUs);
                var tint = old ? Muted : Teal;
                string age = row.Sample == null ? "" : $" · {(old ? "архив · " : "")}{Age(row.Sample.SampleUs)}";
                mapCanvas.DrawCircle(MapPoint(route), 5, tint);
                Caption(MapPoint(route), $"Маршрут · {row.Vehicle}{age}", tint);
            }
            if (row.Destination is { } point && point != row.Guidance && ground.Contains(point))
                DrawTarget(point, $"{row.PlanLabel} · {row.Vehicle}");
        }
        if (view != null)
            foreach (var task in view.Brief.Tasks)
                if (task is { State: TaskState.Active, Destination: { } target } && ground.Contains(target))
                    DrawTarget(target, $"Задача {task.Id} · ред. {task.Revision}");

        void DrawTarget(Point target, string label)
        {
            var destination = MapPoint(target);
            mapCanvas.DrawCircle(destination, 5, Teal, false, 2, true);
            Caption(destination, label, Teal);
        }
    }

    private string MapHeading
    {
        get
        {
            var start = view == null ? episode.Scenario.Environment.StartSecond : view.Map!.StartSecond;
            var time = TimeSpan.FromSeconds(start + episode.NowUs / 1_000_000);
            string grid = showGrid ? $"   ·   клетка {GameGrid.For(episode.Terrain).StepM:0} м" : "";
            return $"{episode.Terrain.Name}   ·   {time:hh\\:mm\\:ss}{grid}";
        }
    }

    private Rect2 MapHeadingBounds => new(98, 12, AtlasUi.Bold.GetStringSize(MapHeading, fontSize: 14).X + 22, 32);

    private void DrawMapForeground()
    {
        // These describe the map and viewpoint, not physical objects. Keep them
        // above even a large aircraft that passes beneath the fixed overlay.
        var box = MapHeadingBounds;
        mapCanvas.DrawRect(box, AtlasUi.Deep);
        MapText(box.Position.X + 11, box.Position.Y + 21, MapHeading, 14, AtlasUi.White, true);
        foreach (var (area, text, size) in mapNotes)
        {
            mapCanvas.DrawRect(area, new Color("fffdf4ed"));
            MapText(area.Position.X + 9, area.Position.Y + 17, text, size, Ink);
        }
    }

    private void MapNote(string text)
    {
        int size = AtlasUi.Body.GetStringSize(text, fontSize: 13).X > MapBounds.Size.X - 62 ? 11 : 13;
        float width = AtlasUi.Body.GetStringSize(text, fontSize: size).X + 18;
        var rect = new Rect2(12, MapBounds.Size.Y - 78 - mapNotes.Count * 28, width, 25);
        labels.Add(rect);
        mapNotes.Add((rect, text, size));
    }

    private void DrawTerrainLabels()
    {
        var ground = episode.Terrain;
        foreach (var (pixel, height) in zoom >= 2 ? relief.DetailLabels : relief.Labels)
        {
            Vector2 at = pixel * ((float)ground.Width / MapSize) * ScaleM - offset;
            var space = new Rect2(at - Vector2.One * 10, Vector2.One * 20);
            if (!MapBounds.Encloses(space) || labels.Any(l => l.Intersects(space))) continue;
            var baseline = at + new Vector2(height > 9 ? -7 : -3.5f, 4);
            mapCanvas.DrawStringOutline(AtlasUi.Body, baseline, $"{height}", fontSize: 12,
                size: 3, modulate: new Color(Parchment, .9f));
            MapText(baseline.X, baseline.Y, $"{height}", 12, Bronze);
            labels.Add(space);
        }
        if (!showGrid) return;
        foreach (float x in new[] { .25f, .75f })
        foreach (float y in new[] { .15f, .85f })
        {
            var at = new Vector2(x, y) * MapBounds.Size;
            Point p = Coordinates(Origin + at);
            var space = new Rect2(at - new Vector2(3, 10), new Vector2(42, 20));
            if (labels.Any(l => l.Intersects(space)) ||
                !ground.Contains(p) || ground.Obstacles.Any(o => o.Center.DistanceTo(p) < o.Radius + 38 / ScaleM)) continue;
            mapCanvas.DrawCircle(at, 2, Ink);
            MapText(at.X + 5, at.Y + 4, $"{ground.HeightAt(p):0.0}", 13, Ink, true);
            labels.Add(space);
        }
    }

    private void DrawLegend()
    {
        mapCanvas.DrawRect(MapBounds, new Color("1b302f52"));
        float scale = Math.Min(MapBounds.Size.X / 600, MapBounds.Size.Y / 600);
        var origin = (MapBounds.Size - Vector2.One * 600 * scale) / 2;
        mapCanvas.DrawSetTransform(origin, 0, Vector2.One * scale);
        var card = new Rect2(22, 55, 556, 490);
        mapCanvas.DrawRect(card, AtlasUi.White);
        mapCanvas.DrawRect(card, AtlasUi.Rule, false);
        MapText(42, 88, "Условные знаки", 21, Ink, true);
        MapText(409, 87, "Esc  ·  Закрыть", 15, Muted);
        (LandmarkKind Kind, string Name)[] signs = [(LandmarkKind.Tree, "Отдельное дерево"),
            (LandmarkKind.House, "Дом"), (LandmarkKind.Block, "Крупное здание"),
            (LandmarkKind.Factory, "Производство"), (LandmarkKind.Rubble, "Завал")];
        (string Color, string Name)[] surfaces = [("82bcb9", "Вода"), ("fff8da", "Дорога"),
            ("dac398", "Тяжёлый грунт"), ("63554a", $"Провал на {Terrain.GapDepth} м"), ("a9bc8d", "Лес")];
        for (int i = 0; i < signs.Length; i++)
        {
            int top = 108 + i * 31;
            mapCanvas.DrawTextureRect(Relief.Sign(signs[i].Kind), new Rect2(43, top, 24, 24), false);
            MapText(81, top + 17, signs[i].Name, 15, Ink);
            var rect = new Rect2(306, top + 4, 31, 17);
            mapCanvas.DrawRect(rect, new Color(surfaces[i].Color));
            mapCanvas.DrawRect(rect, Muted, false);
            if (i is 2 or 3)
                for (int x = 1; x < 5; x++)
                    mapCanvas.DrawLine(rect.Position + new Vector2(x * 5, 15), rect.Position + new Vector2(x * 5 + 6, 2), Bronze, 1, true);
            MapText(351, top + 17, surfaces[i].Name, 15, Ink);
        }
        MapText(42, 270, $"Горизонтали {Relief.Interval}/{Relief.IndexInterval} м. Сетка {GameGrid.For(episode.Terrain).StepM:0} м · A1 юго-запад, буквы →, числа ↑.", 14, Ink);
        MapText(42, 292, "Зум · колесо, + и −; перетаскивание. X →, Y ↓. Адрес и высота при наведении.", 13, Ink);
        MapText(42, 314, "Пустой круг — план или задача. Пунктир ведёт к принятому маршруту.", 14, Ink);
        MapText(42, 336, "Фиолетовый ромб — публикация. Серая метка — архив.", 14, Ink);
        if (view == null)
        {
            MapText(42, 358, "Контуры · K — габариты в масштабе. Квадрат — отделённая часть.", 14, Ink);
            MapText(42, 380, "Крест — участок работ или опасность. Ореол — зона эффекта.", 14, Ink);
            MapText(42, 402, "Силуэт — корпус, малый знак — установленное оборудование.", 14, Ink);
            MapText(42, 424, "При приближении — модель. Группа ×N — отдельные машины.", 14, Ink);
            MapText(42, 446, string.Join("   ·   ", TeamSides.Select(s => TeamPresentation.For(s, TeamSides).Caption)), 14, Ink);
            DrawResearchDetectionLegend();
        }
        else
        {
            MapText(42, 358, "? — тип неизвестен. Заливка — область неопределённости.", 14, Ink);
            MapText(42, 380, "Лучами показано известное направление без точных координат.", 14, Ink);
            MapText(42, 402, "Серый пунктир — архив. Z не определяет тип или сторону.", 14, Ink);
            MapText(42, 424, "Своя техника — после донесения; силуэт по сборке на старте.", 14, Ink);
            MapText(42, 446, string.Join("   ·   ", TeamSides.Select(s => TeamPresentation.For(s, TeamSides).Caption)), 14, Ink);
            if (view.Objective?.Contest?.Kind is BattleKind.Position or BattleKind.Endurance)
                MapText(42, 468, "По метке в круге нельзя определить, кто влияет на захват.", 14, Ink);
        }
        // Use the small gap before the footer, leaving the key's lower edge clear.
        mapCanvas.DrawSetTransform(origin + Vector2.Up * (4 * scale), 0, Vector2.One * scale);
        MapText(42, 490, view == null ? "→ Выстрел   ·   ✦ Попадание   ·   ○ Промах"
            : "✦ Свой выстрел   ·   ○ Наблюдение   ·   Дуга — направление", 13, Ink);
        DrawVitalsLegend();
        mapCanvas.DrawSetTransform(Vector2.Zero);
    }
}
