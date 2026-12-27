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

    // Prepared common geography only. Live obstacles are supplied per query.
    public Terrain(string map = Id)
    {
        MapId = map;
        Name = map switch
        {
            Id => "Лесостепь", City => "Целый город", Ruins => "Разрушенный город",
            _ => throw new InvalidDataException("Неизвестная карта.")
        };
        heights = map == Id ? Hills : TownHeights;
        Surfaces = Array.AsReadOnly(map == Id ? Valley : Streets);
        gap = Surfaces.SingleOrDefault(s => s.Kind == SurfaceKind.Gap);
        Landmarks = Array.AsReadOnly(map switch { Id => Groves, City => Town, _ => DamagedTown });
        Obstacles = Array.AsReadOnly(Landmarks.Select(l => l.Body).ToArray());
    }

    // Height samples in metres, north to south. All maps have a central valley.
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

    private static readonly Landmark[] DamagedTown =
    [
        .. Town.Select(l => l.Id is "b3" or "b7" or "h3" or "f1"
            ? l with { Body = l.Body with { Height = l.Body.Height * .35 } } : l),
        new("r1", LandmarkKind.Rubble, new(new(44, 44), 7, 3)),
        new("r2", LandmarkKind.Rubble, new(new(44, 118), 6, 2)),
        new("r3", LandmarkKind.Rubble, new(new(108, 94), 6, 2))
    ];
}
