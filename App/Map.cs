using Godot;

namespace Nrtk;

public partial class Battle
{
    private const int MapSize = 600;
    private static readonly Vector2 Origin = new(20, 142);
    private static readonly Rect2 MapBounds = new(Vector2.Zero, Vector2.One * MapSize);
    private static readonly Color Bronze = new("794b0a"), Parchment = new("f3eedc");
    private Relief relief = null!;
    private Control mapCanvas = null!, mapTools = null!;
    private bool showGrid = true, showTask = true, contours, legend;
    private Button grid = null!, tasks = null!, shapes = null!, legendButton = null!;
    private float zoom = 1;
    private Vector2 offset;
    private float ScaleM => zoom * MapSize / (float)episode.Terrain.Width;
    private MapPlane Plane => new(mapCanvas, episode.Terrain, ScaleM, offset);
    private Vector2 MapPoint(Point p) => Plane.At(p);
    private Vector2 Pixel(Point p) => Origin + MapPoint(p);
    private Point Coordinates(Vector2 position)
    {
        Vector2 local = (position - Origin + offset) / ScaleM;
        return new(local.X, local.Y);
    }

    private void MapControls()
    {
        var frame = AtlasUi.Place(this, new Control
        {
            Name = "BattleMap", MouseFilter = MouseFilterEnum.Ignore, ClipContents = true
        }, (int)Origin.X, (int)Origin.Y, MapSize, MapSize);
        MoveChild(frame, 0); // Keep notifications above the map.
        mapCanvas = AtlasUi.Place(frame, new Control { MouseFilter = MouseFilterEnum.Ignore }, 0, 0, MapSize, MapSize);
        mapCanvas.Draw += () =>
        {
            if (!HasSession || sheet != null) return;
            DrawMap(view);
            if (view == null) DrawWorld(machines);
            else DrawEstimates(view);
            DrawCaptions(mapCanvas, labels, captions);
            if (legend) DrawLegend();
        };
        mapTools = AtlasUi.Place(this, new Control { Name = "MapTools", MouseFilter = MouseFilterEnum.Ignore },
            (int)Origin.X + MapSize, (int)Origin.Y, 102, MapSize);
        mapTools.Draw += DrawMapTools;
        Button Tool(string text, int y, Action action, string help, int x = 9, int width = 86)
        {
            var button = AtlasUi.Place(mapTools, AtlasUi.ActionButton(text, action, AtlasUi.Pale, Ink), x, y, width, 34);
            button.TooltipText = help;
            return button;
        }
        Tool("−", 174, () => Magnify(.8f, MapBounds.GetCenter()), "Отдалить · колесо вниз", 9, 40);
        Tool("+", 174, () => Magnify(1.25f, MapBounds.GetCenter()), "Приблизить · колесо вверх", 55, 40);
        Tool("Целиком", 215, ResetMap, "Показать всю карту. Перемещение — перетащите карту мышью.");
        grid = Tool("Сетка", 306, () => { showGrid = !showGrid; RefreshControls(); }, "Координаты в метрах");
        tasks = Tool("Задача", 347, () => { showTask = !showTask; RefreshControls(); }, "Известные ориентиры и маршруты");
        shapes = Tool("Контуры", 388, () => { contours = !contours; RefreshControls(); },
            "Расчётные габариты вместо значков · K");
        legendButton = Tool("Легенда", 457, () => { legend = !legend; RefreshControls(); }, "Условные знаки · Esc закрывает");
        var reserve = Tool("Резерв", 558, ShowReserve, "Запасы, заявки, поставки и работы · Пауза · R");
        AtlasUi.Paint(reserve, AtlasUi.Deep, AtlasUi.White);
    }

    private void DrawMapTools()
    {
        void Center(string text, int y, int size, bool strong = false) =>
            mapTools.DrawString(strong ? AtlasUi.Bold : AtlasUi.Body, new(2, y), text,
                HorizontalAlignment.Center, 100, size, Ink);
        mapTools.DrawRect(new Rect2(0, 0, 102, 600), AtlasUi.Paper);
        Center("С", 23, 16, true);
        mapTools.DrawColoredPolygon([new(52, 31), new(41, 66), new(52, 58), new(63, 66)], Ink);
        mapTools.DrawColoredPolygon([new(52, 39), new(52, 55), new(59, 61)], AtlasUi.Paper);
        int distance = new[] { 80, 50, 40, 20, 10, 5 }.First(d => d * ScaleM <= 82);
        float width = distance * ScaleM;
        mapTools.DrawRect(new Rect2(52 - width / 2, 83, width, 6), Ink);
        mapTools.DrawRect(new Rect2(52, 84, width / 2 - 1, 4), Colors.White);
        Center($"{distance} м", 107, 14, true);
        Center("Горизонтали", 135, 13);
        Center($"через {Relief.Interval} м", 152, 13);
        Center("СЛОИ", 293, 12, true);
        Center($"{zoom:0.##}×", 268, 13);
        Center("Запасы", 541, 13);
    }

    private void RefreshLayers()
    {
        static void Toggle(Button button, bool active) =>
            AtlasUi.Paint(button, active ? AtlasUi.Deep : AtlasUi.Pale, active ? AtlasUi.White : Ink);
        Toggle(grid, showGrid);
        Toggle(tasks, showTask);
        shapes.Visible = view == null;
        Toggle(shapes, contours);
        Toggle(legendButton, legend);
    }

    private void ResetMap() => Magnify(0, Vector2.Zero);

    private void Magnify(float factor, Vector2 anchor)
    {
        float next = Mathf.Clamp(zoom * factor, 1, 4);
        offset = (anchor + offset) * (next / zoom) - anchor;
        zoom = next;
        Pan(Vector2.Zero);
        mapTools.QueueRedraw();
    }

    private void Pan(Vector2 delta)
    {
        offset = (offset - delta).Clamp(Vector2.Zero, Vector2.One * (MapSize * (zoom - 1)));
        mapCanvas.QueueRedraw();
    }

    private void MapInput(InputEvent input)
    {
        if (!HasSession || !mapCanvas.IsVisibleInTree()) return;
        if (input is InputEventMouseMotion motion && zoom > 1 &&
            (motion.ButtonMask & (MouseButtonMask.Left | MouseButtonMask.Middle)) != 0 &&
            MapBounds.HasPoint(motion.Position - Origin))
        {
            Pan(motion.Relative);
            AcceptEvent();
            return;
        }
        if (input is not InputEventMouseButton { Pressed: true } click || !MapBounds.HasPoint(click.Position - Origin)) return;
        if (click.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
        {
            Magnify(click.ButtonIndex == MouseButton.WheelUp ? 1.25f : .8f, click.Position - Origin);
            AcceptEvent();
            return;
        }
        if (click.ButtonIndex != MouseButton.Left) return;
        if (GetViewport().GuiGetFocusOwner() is RichTextLabel text) text.ReleaseFocus();
        float distance = 30;
        int nearest = -1;
        for (int i = 0; i < roster.Length; i++)
        {
            if (roster[i].Position is not { } p || !episode.Terrain.Contains(p) ||
                !MapBounds.Grow(22).HasPoint(MapPoint(p))) continue;
            float gap = click.Position.DistanceTo(Pixel(p));
            if (gap < distance) (distance, nearest) = (gap, i);
        }
        if (nearest >= 0) Select(nearest);
    }

    public override string _GetTooltip(Vector2 atPosition)
    {
        if (legend || !HasSession || mapCanvas == null || !mapCanvas.IsVisibleInTree() ||
            !MapBounds.HasPoint(atPosition - Origin)) return "";
        Point p = Coordinates(atPosition);
        Terrain ground = episode.Terrain;
        if (!ground.Contains(p)) return "";
        string surface = ground.SurfaceAt(p) switch
        {
            SurfaceKind.Forest => "Лес", SurfaceKind.Water => "Вода",
            SurfaceKind.Gap => "Провал", SurfaceKind.Road => "Дорога",
            SurfaceKind.Rough => "Тяжёлый грунт", _ => "Грунт"
        };
        string info = $"{surface}   ·   X {p.X:0.0}   Y {p.Y:0.0}   Z {ground.HeightAt(p):0.0} м";
        var landmark = ground.Landmarks.FirstOrDefault(l => p.DistanceTo(l.Body.Center) <= l.Body.Radius);
        if (landmark != null) info += $"\n{landmark.Id}   ·   радиус {landmark.Body.Radius:0.#} м   ·   высота {landmark.Body.Height:0.#} м";
        // Native tooltips can stay open while the simulation advances.
        string details = "";
        foreach (var row in roster)
        {
            if (row.Position is not { } at || !ground.Contains(at) || p.DistanceTo(at) * ScaleM > 18) continue;
            var (label, old) = MachineLabel(row);
            if (row.Sample is { } sample && PositionTime(sample) is { } time)
                label = old ? $"{row.Vehicle} · архив · позиция в {Seconds(time)}"
                    : $"{label} · снимок в {Seconds(sample.SampleUs)}";
            details += $"\n{label}";
        }
        if (view == null)
        {
            foreach (var (part, label) in DetachedLabels())
                if (p.DistanceTo(part.Body.Center) <= Math.Max(part.Body.Radius, 10 / ScaleM))
                    details += $"\n{label} · {PositionText(part.Body.Center)}";
            if (details != "") info += $"\nСостояние на {Seconds(episode.NowUs)}";
        }
        else
        {
            IEnumerable<(Vector2, string)> Archive()
            {
                foreach (var (area, type) in KnownEstimates(view))
                {
                    if (!Stale(area.SampleUs) || !ground.Contains(area.Estimate)) continue;
                    string source = area.Source.ReplaceLineEndings(" ");
                    if (source.Length > 24) source = source[..23] + "…";
                    yield return (MapPoint(area.Estimate), $"{type} · архив · замер в {Seconds(area.SampleUs)}\n" +
                        $"{PositionText(area.Estimate)}{HeightText(area.AltitudeM)} · ±{Measure(area.ErrorM)} м · по данным «{source}»");
                }
            }
            string hint = ArchiveHint(atPosition - Origin, Archive());
            if (hint != "") details += "\n" + hint;
        }
        return info + details;
    }

    private static string ArchiveHint(Vector2 cursor, IEnumerable<(Vector2 At, string Text)> archive, bool result = false)
    {
        const int limit = 8;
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
        labels.Clear();
        captions.Clear();
        mapCanvas.DrawTextureRect(relief.Texture, new Rect2(-offset, Vector2.One * (MapSize * zoom)), false);
        mapCanvas.DrawRect(MapBounds, new Color("898571"), false);
        foreach (var row in roster)
            if (row.Position is { } position && ground.Contains(position))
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

        var start = view == null ? episode.Scenario.Environment.StartSecond : view.Map!.StartSecond;
        var time = TimeSpan.FromSeconds(start + episode.NowUs / 1_000_000);
        string heading = $"{ground.Name}   ·   {time:hh\\:mm\\:ss}";
        float width = AtlasUi.Bold.GetStringSize(heading, fontSize: 14).X + 22;
        var box = new Rect2(34, 26, width, 32);
        if (labels.Any(rect => rect.Intersects(box))) box.Position = new(MapSize - width - 12, 26);
        if (!labels.Any(rect => rect.Intersects(box)))
        {
            mapCanvas.DrawRect(box, AtlasUi.Deep);
            MapText(box.Position.X + 11, box.Position.Y + 21, heading, 14, AtlasUi.White, true);
            labels.Add(box);
        }

        if (view == null)
        {
            var sky = episode.Scenario.Environment.At(episode.NowUs);
            string ceiling = sky.Clouds > 0 ? $" от {sky.CloudBaseM:0.#} м" : "";
            MapNote($"Свет {sky.Daylight:0%}  ·  Туман {sky.Fog:0%}  ·  Облака {sky.Clouds:0%}{ceiling}");
        }
        foreach (var (pixel, height) in zoom >= 2 ? relief.DetailLabels : relief.Labels)
        {
            Vector2 at = pixel * zoom - offset;
            var space = new Rect2(at - Vector2.One * 10, Vector2.One * 20);
            if (!MapBounds.Encloses(space) || labels.Any(l => l.Intersects(space))) continue;
            mapCanvas.DrawCircle(at, height > 9 ? 10 : 8, Parchment);
            MapText(at.X - (height > 9 ? 7 : 3.5f), at.Y + 4, $"{height}", 12, Bronze, true);
            labels.Add(space);
        }
        foreach (float x in new[] { .25f, .75f })
        foreach (float y in new[] { .15f, .85f })
        {
            var at = new Vector2(x, y) * MapSize;
            Point p = Coordinates(Origin + at);
            var space = new Rect2(at - new Vector2(3, 10), new Vector2(42, 20));
            if (labels.Any(l => l.Intersects(space)) ||
                ground.Obstacles.Any(o => o.Center.DistanceTo(p) < o.Radius + 38 / ScaleM)) continue;
            mapCanvas.DrawCircle(at, 2, Ink);
            MapText(at.X + 5, at.Y + 4, $"{ground.HeightAt(p):0.0}", 13, Ink, true);
            labels.Add(space);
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

    private void MapNote(string text)
    {
        int size = AtlasUi.Body.GetStringSize(text, fontSize: 13).X > MapSize - 62 ? 11 : 13;
        var rect = new Rect2(34, MapSize - 36, AtlasUi.Body.GetStringSize(text, fontSize: size).X + 18, 25);
        for (int i = 0; i < 5 && labels.Any(l => l.Intersects(rect)); i++)
            rect.Position = new(i % 2 == 0 ? MapSize - rect.Size.X - 10 : 34, MapSize - 36 - (i + 1) / 2 * 28);
        mapCanvas.DrawRect(rect, new Color("fffdf4eb"));
        MapText(rect.Position.X + 9, rect.Position.Y + 17, text, size, Ink);
        labels.Add(rect);
    }

    private void DrawLegend()
    {
        mapCanvas.DrawRect(MapBounds, new Color("1b302f52"));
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
        MapText(42, 290, $"Горизонтали через {Relief.Interval} м, утолщённые через {Relief.IndexInterval} м. X вправо, Y вниз.", 14, Ink);
        MapText(42, 317, "Масштаб · колесо, + и −. Перетащите карту. Высота при наведении.", 14, Ink);
        MapText(42, 344, "Пустой круг — план или задача. Залитый — принятый маршрут.", 14, Ink);
        MapText(42, 371, "Ромб — публикация. Серая метка с возрастом — архив.", 14, Ink);
        if (view == null)
        {
            MapText(42, 398, "Контуры · K — габариты в масштабе. Квадрат — отделённая часть.", 14, Ink);
            MapText(42, 425, "Крест — участок работ или опасность. Ореол — зона эффекта.", 14, Ink);
            MapText(42, 452, "Крыло — доступен самолётный режим. Винты — только висение.", 14, Ink);
            MapText(42, 479, "СВ — свет, ЗВ — звук, К — камера, СТ — другая станция.", 14, Ink);
            MapText(42, 506, "Круг и шестиугольник обозначают разные стороны.", 14, Ink);
        }
        else
        {
            MapText(42, 398, "Круг с точкой — оценка. Заливка — область неопределённости.", 14, Ink);
            MapText(42, 425, "Лучами показано известное направление без точных координат.", 14, Ink);
            MapText(42, 452, "Серый пунктир — архив. Наведите курсор на центр оценки.", 14, Ink);
            MapText(42, 479, "Знак своей техники появляется после получения её позиции.", 14, Ink);
            MapText(42, 506, "СТ — стационарное устройство. Пунктир ведёт к точке маршрута.", 14, Ink);
            if (view.Objective?.Contest?.Kind is BattleKind.Position or BattleKind.Endurance)
                MapText(42, 533, "По метке в круге нельзя определить, кто влияет на захват.", 14, Ink);
        }
    }
}
