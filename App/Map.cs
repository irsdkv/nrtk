using Godot;

namespace Nrtk;

public partial class Battle
{
    private const int MapSize = 576;
    private static readonly Vector2 Origin = new(54, 130);
    private static readonly Color Bronze = new("835414"), Parchment = new("f3eedc");
    private Relief relief = null!;
    private bool showGrid = true, showTask = true, contours, legend;
    private Button grid = null!, tasks = null!, shapes = null!, legendButton = null!;
    private float ScaleM => MapSize / (float)episode.Terrain.Width;
    private Vector2 Pixel(Point p) => Origin + new Vector2((float)p.X, (float)p.Y) * ScaleM;

    private void MapControls()
    {
        var reserve = MakeButton("Резерв · R", 152, 718, 129, 32, ShowReserve);
        reserve.TooltipText = "Запасы, заявки, поставки и работы · Пауза";
        Paint(reserve, Teal, Colors.White);
        grid = MakeButton("Сетка", 290, 718, 76, 32, () => { showGrid = !showGrid; RefreshControls(); });
        tasks = MakeButton("Задача", 373, 718, 81, 32, () => { showTask = !showTask; RefreshControls(); });
        shapes = MakeButton("Контуры", 461, 718, 94, 32, () => { contours = !contours; RefreshControls(); });
        shapes.TooltipText = "Расчётные габариты вместо значков · K";
        legendButton = MakeButton("Легенда", 562, 718, 96, 32, () => { legend = !legend; RefreshControls(); });
    }

    private void RefreshLayers()
    {
        static void Toggle(Button button, bool active) =>
            Paint(button, active ? Ink : new("dedfce"), active ? Colors.White : Ink);
        Toggle(grid, showGrid);
        Toggle(tasks, showTask);
        shapes.Visible = view == null;
        Toggle(shapes, contours);
        Toggle(legendButton, legend);
    }

    public override string _GetTooltip(Vector2 atPosition)
    {
        if (legend || relief == null) return "";
        var local = (atPosition - Origin) / ScaleM;
        Point p = new(local.X, local.Y);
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
        if (landmark != null) info += $"\nПреграда   ·   радиус {landmark.Body.Radius:0.#} м   ·   высота {landmark.Body.Height:0.#} м";
        return info;
    }

    private static readonly string[] Directions = ["В", "ЮВ", "Ю", "ЮЗ", "З", "СЗ", "С", "СВ"];

    private string Report(Observation observation, bool logged = false)
    {
        string channel = observation.Channel switch
        {
            SensorChannel.Visual => "Камера", SensorChannel.Sound => "Звук",
            SensorChannel.Heat => "Тепло", SensorChannel.Vibration => "Вибрация",
            SensorChannel.Radio => "Радио", SensorChannel.Radar => "Радар",
            SensorChannel.Rangefinder => "Дальномер", SensorChannel.Lidar => "Лидар",
            _ => throw new InvalidOperationException()
        };
        string source = observation.ByOperator ? "оператор" : "прибор";
        string location = observation.Area is { } c
            ? $"X {Measure(c.Estimate.X)}  Y {Measure(c.Estimate.Y)}{HeightText(c.AltitudeM)} ±{Measure(c.ErrorM)} м"
            : observation.Sector is int sector ? $"сектор {Directions[sector]}" : "место неизвестно";
        string when = logged ? $"замер {At(observation.SampleUs)}" : $"{Age(observation.SampleUs)} назад";
        string kind = observation.Type ?? (observation.Environmental ? "Среда · тип неизвестен" : "Тип неизвестен");
        return $"№{observation.Measurement + 1} · {channel} · {source} · {when}\n{kind} · {location}";
    }

    private void DrawMap(ActorView? view)
    {
        var ground = episode.Terrain;
        DrawRect(new Rect2(0, 76, 684, 684), Parchment);
        DrawTexture(relief.Texture, Origin);
        DrawRect(new Rect2(Origin, new Vector2(MapSize, MapSize)), new Color("898571"), false);
        Text(23, 100, ground.Name, 16, Ink, true);
        var time = TimeSpan.FromSeconds(episode.Scenario.Environment.StartSecond + episode.NowUs / 1_000_000);
        Text(224, 100, $"{time:hh\\:mm\\:ss}", 14, Ink);
        if (view == null)
        {
            var sky = episode.Scenario.Environment.At(episode.NowUs);
            string ceiling = sky.Clouds > 0 ? $" от {sky.CloudBaseM:0.#} м" : "";
            Text(300, 100, $"Свет {sky.Daylight:0%}  ·  Туман {sky.Fog:0%}  ·  Облака {sky.Clouds:0%}{ceiling}", 14, Ink);
        }
        if (showGrid)
        {
            var line = new Color("4b5c5340");
            for (int m = 0; m <= ground.Width; m += Terrain.Grid)
            {
                DrawLine(Pixel(new(m, 0)), Pixel(new(m, ground.Height)), line);
                DrawLine(Pixel(new(0, m)), Pixel(new(ground.Width, m)), line);
                Text(Origin.X + m * ScaleM - 9, 123, $"{m}", 12, Ink);
                Text(20, Origin.Y + m * ScaleM + 4, $"{m}", 12, Ink);
            }
        }
        Vector2 north = new(656, 150);
        Text(650, 128, "С", 16, Ink, true);
        DrawColoredPolygon([north + Vector2.Up * 16, north + new Vector2(-8, 10), north, north + new Vector2(8, 10)], Ink);
        DrawRect(new Rect2(22, 731, 20 * ScaleM, 6), Ink);
        DrawRect(new Rect2(22 + 10 * ScaleM, 732, 10 * ScaleM - 1, 4), Colors.White);
        Text(101, 739, "20 м", 13, Ink, true);
        foreach (var (pixel, height) in relief.Labels)
        {
            Vector2 at = Origin + pixel;
            DrawCircle(at, height > 9 ? 10 : 8, Parchment);
            Text(at.X - (height > 9 ? 8 : 4), at.Y + 4, $"{height}", 12, Bronze, true);
        }
        foreach (var landmark in ground.Landmarks)
            DrawLandmark(landmark.Kind, Pixel(landmark.Body.Center), (float)landmark.Body.Radius * ScaleM);
        foreach (var spot in new Point[] { new(40, 20), new(120, 40), new(40, 140), new(120, 140) })
        {
            if (ground.Obstacles.Any(o => o.Center.DistanceTo(spot) < o.Radius + 6) ||
                relief.Labels.Any(l => (Origin + l.Pixel).DistanceTo(Pixel(spot)) < 17)) continue;
            var marker = Pixel(spot);
            DrawCircle(marker, 2, Ink);
            Text(marker.X + 4, marker.Y + 4, $"{ground.HeightAt(spot):0.0}", 13, Ink, true);
        }

        labels.Clear();
        // Reserve only visible positions before captions compete for map space.
        foreach (var row in roster)
            if (row.Position is { } position && ground.Contains(position))
                labels.Add(new Rect2(Pixel(position) - Vector2.One * 16, Vector2.One * 32));
        DrawPublications();
        if (!showTask) return;
        // The initial waypoint and the last admitted destination can differ.
        // An actor only sees a route received in that actor's own telemetry.
        foreach (var row in roster)
        {
            if (view == null && row != Selected) continue;
            if (row.Guidance is { } route && ground.Contains(route))
            {
                var tint = row.Sample is { } sample && Stale(sample.SampleUs) ? Muted : Teal;
                var age = row.Sample == null ? "" : $" · {Age(row.Sample.SampleUs)} назад";
                DrawCircle(Pixel(route), 5, tint);
                Caption(Pixel(route), $"Маршрут · {row.Vehicle}{age}", tint);
            }
            if (row.Destination is { } point && point != row.Guidance && ground.Contains(point))
                DrawTarget(point, $"Исходная точка · {row.Vehicle}");
        }

        void DrawTarget(Point target, string label)
        {
            var destination = Pixel(target);
            DrawCircle(destination, 5, Teal, false, 2, true);
            Caption(destination, label, Teal);
        }

        if (view != null)
        {
            foreach (var task in view.Brief.Tasks)
                if (task is { State: TaskState.Active, Destination: { } target } && ground.Contains(target))
                    DrawTarget(target, $"Задача · {task.Id}");
            return;
        }
        foreach (var goal in episode.Scenario.Goals.DistinctBy(g => (g.Center, g.RadiusM)))
        {
            var p = Pixel(goal.Center);
            float r = (float)goal.RadiusM * ScaleM;
            DrawCircle(p, r, new Color("e3ae3124"));
            for (int n = 0; n < 48; n++)
                DrawArc(p, r, n * Mathf.Tau / 48, (n + 0.6f) * Mathf.Tau / 48, 4, Bronze, 1.8f, true);
            Caption(p + Vector2.Up * r, "Зона цели", Bronze);
        }
    }

    private void DrawLandmark(LandmarkKind kind, Vector2 p, float r)
    {
        Color dark = kind == LandmarkKind.Tree ? new("335e47") : new("655c4c");
        DrawCircle(p, r, dark, true, -1, true);
        switch (kind)
        {
            case LandmarkKind.Tree:
                DrawCircle(p, r - 1.5f, new Color("78a56a"));
                DrawArc(p, r * .7f, 3.5f, 5.3f, 12, new Color("c2d291"), 2, true);
                DrawCircle(p, 2, dark);
                break;
            case LandmarkKind.Rubble:
                for (int i = -1; i <= 1; i++)
                {
                    var offset = Vector2.One * r * (i * .26f);
                    var stroke = new Vector2(1, -1) * r * (.54f - Math.Abs(i) * .13f);
                    DrawLine(p + offset - stroke, p + offset + stroke, Parchment, 2, true);
                }
                break;
            default:
                var size = new Vector2(1.5f, 1.14f) * r;
                DrawCircle(p, r - 1.4f, new Color("c9bdad"));
                DrawRect(new Rect2(p - size / 2, size), dark);
                if (kind == LandmarkKind.Factory)
                    for (int i = -1; i <= 1; i++)
                        DrawLine(p + new Vector2(i * r * .4f, -r * .38f), p + new Vector2(i * r * .4f, r * .38f), Parchment, 2);
                else
                    DrawLine(p + Vector2.Left * r * .6f, p + Vector2.Right * r * .6f, Parchment, 1.5f);
                break;
        }
    }

    private void DrawLegend()
    {
        DrawRect(new Rect2(74, 150, 536, view == null ? 391 : 344), new Color("fffdf4"));
        DrawRect(new Rect2(74, 150, 536, view == null ? 391 : 344), Ink, false, 1);
        Text(96, 182, "Условные знаки", 21, Ink, true);
        Text(300, 181, $"Горизонтали {Relief.Interval} м", 14, Muted);
        Text(470, 181, "Esc  ·  Закрыть", 14, Muted);
        DrawLandmark(LandmarkKind.Tree, new(114, 217), 12);
        DrawLandmark(LandmarkKind.House, new(114, 253), 12);
        DrawLandmark(LandmarkKind.Factory, new(114, 289), 12);
        DrawLandmark(LandmarkKind.Rubble, new(114, 325), 12);
        string[] landmarks = ["Дерево", "Застройка", "Производство", "Завал"];
        for (int i = 0; i < landmarks.Length; i++) Text(139, 222 + i * 36, landmarks[i], 15, Ink);
        (string Color, string Name)[] surfaces = [("74bbcf", "Вода"), ("fffdfa", "Дорога"),
            ("dac398", "Тяжёлый грунт"), ("635953", $"Провал на {Terrain.GapDepth} м")];
        for (int i = 0; i < surfaces.Length; i++)
        {
            var rect = new Rect2(344, 208 + i * 36, 31, 17);
            DrawRect(rect, new Color(surfaces[i].Color));
            DrawRect(rect, Muted, false);
            if (i >= 2)
                for (int x = 1; x < 5; x++)
                    DrawLine(rect.Position + new Vector2(x * 5, 15), rect.Position + new Vector2(x * 5 + 6, 2), Bronze, 1, true);
            Text(389, 222 + i * 36, surfaces[i].Name, 15, Ink);
        }
        Text(96, 365, "X — вправо, Y — вниз. Наведите курсор, чтобы увидеть высоту.", 15, Ink);
        Text(96, 392, "Пунктир ведёт к точке. Залитый круг — принятый маршрут.", 15, Ink);
        Text(96, view == null ? 515 : 470, "Ромб — публикация. Серый цвет с возрастом — старая запись.", 15, Ink);
        if (view == null)
        {
            Text(96, 419, "Слой «Контуры» показывает габариты частей в масштабе карты.", 15, Ink);
            Text(96, 443, "Крест — объект работ или опасность. Ореол — зона эффекта.", 15, Ink);
            Text(96, 467, "Крыло — самолётный режим доступен. Винты — только висение.", 15, Ink);
            Text(96, 491, "СВ — свет, ЗВ — звук, К — камера, СТ — другая станция.", 15, Ink);
        }
        else
        {
            Text(96, 419, "Круг с точкой — оценка, заливка — область неопределённости.", 15, Ink);
            Text(96, 443, "Серый пунктир и подпись «архив» — устаревшие сведения.", 15, Ink);
        }
    }
}
