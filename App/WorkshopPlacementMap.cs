using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private sealed partial class PositionMap
    {
        private enum Sign { Landmark, Obstacle, Hazard, Station }
        private readonly List<(Sign Sign, Vector2 Center, float Radius, float Symbol, string Hint)> features = [];

        private IEnumerable<string> FeatureHints(Vector2 pointer) =>
            features.Where(f => pointer.DistanceTo(f.Center) <= f.Radius ||
                    f.Symbol > 0 && new Rect2(f.Center, Vector2.Zero).Grow(f.Symbol + 1).HasPoint(pointer))
                .OrderBy(f => pointer.DistanceSquaredTo(f.Center)).Select(f => f.Hint);

        public string ShowFeatures(Scenario plan)
        {
            var vehicles = GetChildren().OfType<Button>().Select(b => b.GetRect()).ToArray();
            void Add(Sign sign, Point at, string title, double radius = 0)
            {
                if (!Terrain.Contains(at)) return;
                var center = MapPixel(Terrain, Size, at);
                // The icon remains visible around a vehicle at the same point. Only the ring is to scale.
                float symbol = sign == Sign.Landmark ? 0 : vehicles.Any(v => v.HasPoint(center)) ? 14 : 7;
                string detail = sign == Sign.Station ? "не мешает размещению" : $"радиус {radius} м";
                features.Add((sign, center, (float)(radius * Size.X / Terrain.Width), symbol,
                    $"{title}\n{Location(at)} · {detail}"));
            }

            foreach (var site in plan.Sites)
            {
                string type = site.Kind switch
                {
                    SiteKind.Barrier => "Заслон", SiteKind.Rubble => "Завал", SiteKind.Net => "Сетка",
                    SiteKind.Mine => "Мина", SiteKind.Trap => "Ловушка", _ => "Растяжка"
                };
                string name = type == site.Id ? type : $"{type} «{Caption(site.Id)}»";
                bool solid = site.Hazard == null;
                Add(solid ? Sign.Obstacle : Sign.Hazard, site.Body.Center,
                    $"{(solid ? "Препятствие" : "Опасность")} · {name}", site.Body.Radius);
            }
            foreach (var node in plan.Terminals)
                if (node.Station is { } station)
                    Add(Sign.Station, new(station.Position.X, station.Position.Y),
                        $"Станция · {Caption(TeamPresentation.Name(station.Side))} · {Caption(node.Id)}");

            // Relief already draws the permanent features at their model radius.
            foreach (var item in Terrain.Landmarks)
            {
                var name = item.Kind switch
                {
                    LandmarkKind.Tree => "Дерево", LandmarkKind.House => "Дом", LandmarkKind.Block => "Здание",
                    LandmarkKind.Factory => "Производство", _ => "Завал"
                };
                Add(Sign.Landmark, item.Body.Center, $"Препятствие · {name}", item.Body.Radius);
            }
            Draw += DrawFeatures;
            var legend = new List<string>();
            if (features.Any(f => f.Sign == Sign.Obstacle)) legend.Add("× Препятствие");
            if (features.Any(f => f.Sign == Sign.Hazard)) legend.Add("△ Опасность");
            if (features.Any(f => f.Sign == Sign.Station)) legend.Add("◇ Станция связи");
            return string.Join("    ", legend);
        }

        private void DrawFeatures()
        {
            foreach (var (sign, center, radius, symbol, _) in features)
            {
                if (sign == Sign.Landmark) continue;
                var color = sign == Sign.Station ? new Color("264d83") : sign == Sign.Hazard ? A.Rust : A.Ink;
                var x = Vector2.Right * symbol;
                var y = Vector2.Down * symbol;
                void Stroke(params Vector2[] points)
                {
                    DrawPolyline(points, A.White, 4, true);
                    DrawPolyline(points, color, 2, true);
                }
                if (sign == Sign.Station)
                {
                    Stroke(center - x, center - y, center + x, center + y, center - x);
                    continue;
                }
                if (sign == Sign.Hazard)
                    Stroke(center - y, center + x + y * .7f, center - x + y * .7f, center - y);
                else
                {
                    Stroke(center - x - y, center + x + y);
                    Stroke(center - x + y, center + x - y);
                }
                DrawArc(center, radius, 0, Mathf.Tau, 48, color, 1, true);
            }
        }
    }
}
