namespace Nrtk;

public enum SurfaceKind { Soil, Road, Rough, Water, Gap, Forest }
public enum LandmarkKind { Tree, House, Block, Factory, Rubble }

public sealed record SurfacePatch(SurfaceKind Kind, double X, double Y, double Width, double Height)
{
    // The rim of a drop still supports the body. Allow for roundoff at a cut.
    internal bool Contains(Point p) => Kind == SurfaceKind.Gap
        ? X + 1e-9 < p.X && p.X < X + Width - 1e-9 && Y + 1e-9 < p.Y && p.Y < Y + Height - 1e-9
        : X <= p.X && p.X <= X + Width && Y <= p.Y && p.Y <= Y + Height;
}

public sealed record Landmark(string Id, LandmarkKind Kind, Obstacle Body);

public sealed partial class Terrain
{
    public const string Id = "valley-1", City = "city-1", Ruins = "ruins-1";
    public const double GapDepth = 2;
    public const int Grid = 20;

    public string MapId { get; }
    public string Name { get; }
    public IReadOnlyList<SurfacePatch> Surfaces { get; }
    public IReadOnlyList<Landmark> Landmarks { get; }
    public IReadOnlyList<Obstacle> Obstacles { get; }
    private readonly int[,] heights;
    private readonly SurfacePatch? gap;

    public static IReadOnlyList<string> MapIds { get; }

    // Prepared common geography only. Live obstacles are supplied per query.
    public Terrain(string map = Id)
    {
        var plan = Maps.FirstOrDefault(m => m.Id == map) ?? throw new InvalidDataException("Неизвестная карта.");
        MapId = plan.Id;
        Name = plan.Name;
        heights = plan.Heights;
        Surfaces = Array.AsReadOnly(plan.Surfaces);
        gap = Surfaces.SingleOrDefault(s => s.Kind == SurfaceKind.Gap);
        Landmarks = Array.AsReadOnly(plan.Landmarks);
        Obstacles = Array.AsReadOnly(Landmarks.Select(l => l.Body).ToArray());
    }

    private sealed record Map(string Id, string Name, int[,] Heights, SurfacePatch[] Surfaces, Landmark[] Landmarks)
    {
        public Map Damaged(string id, string name, string[] buildings, params Landmark[] rubble) =>
            new(id, name, Heights, Surfaces,
                [.. Landmarks.Select(l => buildings.Contains(l.Id)
                    ? l with { Body = l.Body with { Height = l.Body.Height * .35 } } : l), .. rubble]);
    }

    private static readonly Map[] Maps;

    static Terrain()
    {
        var town = new Map(City, "Целый город", TownHeights, Streets, Town);
        var canal = Canal();
        var works = WorksDistrict();
        var district = BroadDistrict();
        Maps =
        [
            new(Id, "Лесостепь", Hills, Valley, Groves), town,
            town.Damaged(Ruins, "Разрушенный город", ["b3", "b7", "h3", "f1"],
                new("r1", LandmarkKind.Rubble, new(new(44, 44), 7, 3)),
                new("r2", LandmarkKind.Rubble, new(new(44, 118), 6, 2)),
                new("r3", LandmarkKind.Rubble, new(new(108, 94), 6, 2))),
            Ford(), Ridge(), ThreeGroves(), canal,
            canal.Damaged("canal-ruins-1", "Набережная · руины", ["Гостиница", "Склад", "Школа"],
                new("Северный мост", LandmarkKind.Rubble, new(new(120, 40), 8, 3)),
                new("Обвал у школы", LandmarkKind.Rubble, new(new(60, 180), 7, 3)),
                new("Завал у склада", LandmarkKind.Rubble, new(new(180, 180), 8, 3))),
            works,
            works.Damaged("works-ruins-1", "Заводы · руины", ["Литейный цех", "Элеватор", "Управление", "Депо"],
                new("Завал у проходной", LandmarkKind.Rubble, new(new(120, 240), 12, 4)),
                new("Северные ворота", LandmarkKind.Rubble, new(new(240, 120), 11, 4)),
                new("Обвал у депо", LandmarkKind.Rubble, new(new(360, 240), 12, 4)),
                new("Южные ворота", LandmarkKind.Rubble, new(new(240, 360), 11, 4))),
            RiverBasin(), district,
            district.Damaged("district-ruins-1", "Заречье · руины", ["Северный корпус", "Управление",
                "Западная башня", "Ратуша", "Восточная башня", "Литейный цех", "Депо", "Элеватор"],
                new("Завал северного проезда", LandmarkKind.Rubble, new(new(400, 280), 24, 5)),
                new("Обвал южного проезда", LandmarkKind.Rubble, new(new(1200, 1800), 24, 5)),
                new("Обломки управления", LandmarkKind.Rubble, new(new(1420, 190), 23, 4)),
                new("Обломки литейного цеха", LandmarkKind.Rubble, new(new(1410, 1570), 25, 5)))
        ];
        MapIds = Array.AsReadOnly(Maps.Select(m => m.Id).ToArray());
    }

    // Fixed hill profiles are sampled once on the same triangular mesh as the hand-drawn grids.
    private static int[,] Relief(int size, params (int X, int Y, int RadiusX, int RadiusY, int Height)[] hills)
    {
        int count = size / Grid + 1;
        var samples = new int[count, count];
        for (int y = 0; y < count; y++)
        for (int x = 0; x < count; x++)
        foreach (var hill in hills)
        {
            double dx = (double)(x * Grid - hill.X) / hill.RadiusX;
            double dy = (double)(y * Grid - hill.Y) / hill.RadiusY;
            double profile = Math.Max(0, 1 - dx * dx - dy * dy);
            samples[y, x] = Math.Max(samples[y, x], (int)Math.Round(hill.Height * profile * profile));
        }
        return samples;
    }

    // Height samples in metres, north to south.
    private static readonly int[,] Hills =
    {
        { 3,  6, 4, 2, 0, 2,  4,  3, 1 },
        { 5, 11, 8, 3, 0, 4,  8,  5, 2 },
        { 2,  4, 5, 1, 0, 2,  6, 10, 6 },
        { 0,  1, 1, 0, 0, 0,  1,  1, 2 },
        { 0,  0, 0, 0, 0, 0,  0,  0, 0 },
        { 1,  1, 0, 0, 0, 0,  1,  1, 0 },
        { 3,  5, 8, 3, 0, 1,  4,  6, 3 },
        { 1,  4, 9, 6, 0, 3, 11,  7, 2 },
        { 1,  2, 4, 3, 0, 1,  5,  3, 1 }
    };

    private static readonly int[,] TownHeights =
    {
        { 3, 4, 6, 6, 4, 2, 1, 0, 1 },
        { 3, 5, 7, 5, 3, 2, 1, 0, 1 },
        { 1, 3, 4, 3, 2, 1, 1, 0, 1 },
        { 0, 1, 1, 1, 1, 1, 0, 0, 0 },
        { 0, 0, 0, 0, 0, 0, 0, 0, 0 },
        { 0, 0, 1, 1, 0, 0, 0, 0, 0 },
        { 0, 1, 2, 2, 1, 1, 1, 0, 1 },
        { 1, 2, 3, 4, 4, 3, 2, 0, 2 },
        { 2, 3, 5, 6, 5, 4, 2, 0, 1 }
    };

    // Last patch wins, including on road crossings and bridges.
    private static readonly SurfacePatch[] Valley =
    [
        new(SurfaceKind.Forest, 19, 33, 28, 17),
        new(SurfaceKind.Forest, 42, 49, 23, 19),
        new(SurfaceKind.Forest, 102, 24, 24, 24),
        new(SurfaceKind.Forest, 114, 43, 28, 23),
        new(SurfaceKind.Forest, 4, 99, 20, 23),
        new(SurfaceKind.Forest, 29, 108, 32, 22),
        new(SurfaceKind.Forest, 95, 97, 19, 18),
        new(SurfaceKind.Forest, 120, 118, 30, 27),
        new(SurfaceKind.Road, 0, 77, 160, 6),
        new(SurfaceKind.Road, 11, 0, 5, 77),
        new(SurfaceKind.Road, 108, 83, 5, 77),
        new(SurfaceKind.Rough, 70, 0, 20, 160),
        new(SurfaceKind.Water, 72, 0, 6, 64),
        new(SurfaceKind.Water, 48, 26, 24, 2),
        new(SurfaceKind.Water, 83, 94, 6, 66),
        new(SurfaceKind.Water, 89, 143, 19, 3),
        new(SurfaceKind.Gap, 62, 96, 6, 6)
    ];

    private static readonly SurfacePatch[] Streets =
    [
        new(SurfaceKind.Rough, 82, 99, 47, 55),
        new(SurfaceKind.Forest, 85, 49, 24, 20),
        new(SurfaceKind.Water, 136, 0, 8, 160),
        new(SurfaceKind.Road, 134, 70, 12, 20),
        new(SurfaceKind.Road, 0, 76, 160, 8),
        new(SurfaceKind.Road, 0, 41, 134, 6),
        new(SurfaceKind.Road, 0, 121, 80, 6),
        new(SurfaceKind.Road, 41, 0, 6, 160),
        new(SurfaceKind.Road, 76, 0, 8, 160),
        new(SurfaceKind.Road, 112, 0, 6, 96),
        new(SurfaceKind.Road, 80, 91, 80, 5)
    ];

    private static readonly Landmark[] Groves =
    [
        new("t1", LandmarkKind.Tree, new(new(30, 40), 4, 5)),
        new("t2", LandmarkKind.Tree, new(new(38, 43), 2, 4)),
        new("t3", LandmarkKind.Tree, new(new(57, 58), 5, 6)),
        new("t4", LandmarkKind.Tree, new(new(112, 35), 6, 7)),
        new("t5", LandmarkKind.Tree, new(new(125, 55), 3, 4)),
        new("t6", LandmarkKind.Tree, new(new(132, 58), 2, 3)),
        new("t7", LandmarkKind.Tree, new(new(17, 111), 3, 5)),
        new("t8", LandmarkKind.Tree, new(new(46, 120), 6, 6)),
        new("t9", LandmarkKind.Tree, new(new(53, 114), 2, 3)),
        new("t10", LandmarkKind.Tree, new(new(101, 105), 4, 5)),
        new("t11", LandmarkKind.Tree, new(new(128, 132), 5, 6)),
        new("t12", LandmarkKind.Tree, new(new(137, 129), 3, 5))
    ];

    private static readonly Landmark[] Town =
    [
        new("b1", LandmarkKind.Block, new(new(12, 14), 9, 14)),
        new("b2", LandmarkKind.Block, new(new(30, 14), 8, 16)),
        new("b3", LandmarkKind.Block, new(new(25, 32), 7, 12)),
        new("b4", LandmarkKind.Block, new(new(61, 21), 12, 21)),
        new("b5", LandmarkKind.Block, new(new(97, 24), 10, 16)),
        new("b6", LandmarkKind.Block, new(new(17, 60), 10, 12)),
        new("b7", LandmarkKind.Block, new(new(60, 60), 10, 18)),
        new("b8", LandmarkKind.Block, new(new(126, 56), 7, 10)),
        new("t1", LandmarkKind.Tree, new(new(91, 54), 3, 6)),
        new("t2", LandmarkKind.Tree, new(new(99, 61), 4, 7)),
        new("h1", LandmarkKind.House, new(new(12, 104), 5, 4)),
        new("h2", LandmarkKind.House, new(new(29, 104), 5, 6)),
        new("h3", LandmarkKind.House, new(new(59, 110), 6, 5)),
        new("h4", LandmarkKind.House, new(new(14, 142), 6, 6)),
        new("h5", LandmarkKind.House, new(new(29, 142), 6, 5)),
        new("h6", LandmarkKind.House, new(new(59, 142), 6, 4)),
        new("f1", LandmarkKind.Factory, new(new(108, 113), 12, 11)),
        new("f2", LandmarkKind.Factory, new(new(97, 141), 11, 10)),
        new("f3", LandmarkKind.Factory, new(new(122, 144), 10, 8))
    ];
}
