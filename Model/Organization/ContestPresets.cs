namespace Nrtk;

public static class ContestPresets
{
    // Use the bundled pass and the workshop's supplied catalog, after resolving naming conflicts.
    public static Scenario Create(Scenario pass, Catalog catalog, BattleKind kind, string? playerSide,
        Build[]? defenders = null)
    {
        var plan = pass with { PlayerSide = playerSide, EndWhen = pass.Actors[0].Side };
        return kind switch
        {
            BattleKind.Position => Position(plan, catalog),
            BattleKind.Elimination => Elimination(plan, catalog),
            BattleKind.Endurance => Endurance(plan, catalog, defenders),
            BattleKind.Flag => Flag(plan, catalog),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    private static Scenario Position(Scenario pass, Catalog catalog)
    {
        var north = pass.Actors[0];
        var south = pass.Actors[1];
        var center = new Point(80, 80);
        return pass with
        {
            DurationUs = 75_000_000,
            Contest = new(BattleKind.Position, 15),
            Vehicles =
            [
                Place(north, Field(catalog, "Флюорит"), new(18, 80), 0),
                Place(south, Field(catalog, "Пласт Жар"), new(139, 80), Math.PI)
            ],
            Actors =
            [
                north with
                {
                    Destination = new(74, 80),
                    InitialInfo = "Займите позицию и удерживайте её без соперника. Для захвата нужен рабочий привод."
                },
                south with
                {
                    Destination = new(91, 80),
                    InitialInfo = "Въезд в зону с рабочим приводом прерывает захват. Для смены маршрута укажите, например, «К точке 82 80»."
                }
            ],
            Goals = [.. pass.Goals.Select(g => new Goal(g.Side, center, 16, FunctionKind.Drive))]
        };
    }

    private static Scenario Elimination(Scenario pass, Catalog catalog)
    {
        var north = pass.Actors[0];
        var south = pass.Actors[1];
        return pass with
        {
            Map = Terrain.City, DurationUs = 90_000_000, Contest = new(BattleKind.Elimination),
            Vehicles =
            [
                Place(north, Field(catalog, "Морена Всплеск"), new(19, 80), 0),
                Place(south, Field(catalog, "Флюорит"), new(150, 80), Math.PI)
            ],
            Actors =
            [
                north with
                {
                    Destination = new(70, 80),
                    InitialInfo = "Уничтожьте платформу соперника. Отказ привода или камеры ещё не означает победу."
                },
                south with
                {
                    Destination = new(105, 80),
                    InitialInfo = "Сохраните платформу до конца боя. Удерживать точку не требуется."
                }
            ]
        };
    }

    private static Scenario Flag(Scenario pass, Catalog catalog)
    {
        var north = pass.Actors[0];
        var south = pass.Actors[1];
        var home = new Point(18, 97);
        var flag = new Point(100, 100);
        return pass with
        {
            Map = "ford-1", DurationUs = 120_000_000, Contest = new(BattleKind.Flag),
            Vehicles =
            [
                Place(north, Field(catalog, "Морена Всплеск"), home, 0),
                Place(south, Field(catalog, "Флюорит"), new(169, 103), Math.PI)
            ],
            Actors =
            [
                north with
                {
                    Destination = new(94, 97),
                    InitialInfo = "Заберите флаг и вернитесь на базу. Для автоматического возврата снимите своё указание о маршруте."
                },
                south with
                {
                    Destination = new(106, 103),
                    InitialInfo = "В зоне флага машина с рабочим приводом мешает захвату. Коснитесь потерянного флага, чтобы вернуть его."
                }
            ],
            Goals = [new(north.Side, home, 10, FunctionKind.Drive), new(south.Side, flag, 9, FunctionKind.Drive)]
        };
    }

    public static Build[] DefenseOptions(Catalog catalog) =>
    [
        Field(catalog, "Самородок Глаз"), Field(catalog, "Флюорит"), Field(catalog, "Пласт Жар"),
        Field(catalog, "Морена Всплеск"), Field(catalog, "Оникс Двойка")
    ];

    private static Scenario Endurance(Scenario pass, Catalog catalog, Build[]? defenders)
    {
        var north = pass.Actors[0];
        var south = pass.Actors[1];
        defenders ??= [Field(catalog, "Морена Всплеск"), Field(catalog, "Оникс Двойка")];
        int[] spots = [240, 230, 250];
        if (defenders.Length == 0 || defenders.Length > spots.Length)
            throw new InvalidDataException("Выберите от одной до трёх машин для трёх стартовых мест обороны.");

        List<Placement> vehicles = [];
        List<ActorProfile> actors = [];
        void Add(ActorProfile lead, int number, Build build, int from, int to, int y)
        {
            bool attack = lead == north;
            string suffix = number == 1 ? "" : $" {number}";
            string name = lead.Vehicle + suffix;
            var actor = lead with
            {
                Vehicle = name, Actor = lead.Actor + suffix, Destination = new(to, y),
                Feeds = [new(name, Live: true)], CanUsePayload = build.Assembly.Charges > 0,
                InitialInfo = attack ? "Займите позицию или уничтожьте все защищаемые платформы."
                    : "Удерживайте позицию машиной с рабочим приводом. Сохраните хотя бы одну платформу."
            };
            actors.Add(actor);
            vehicles.Add(Place(actor, build, new(from, y), attack ? 0 : Math.PI));
        }

        for (int i = 0; i < defenders.Length; i++) Add(south, i + 1, defenders[i], 464, 402, spots[i]);

        // Three groups share the same corridor. Distinct routes and travel times
        // produce the successive arrivals. All units and their supplies are on the map.
        Build direct = Field(catalog, "Кварц Башня"), area = Field(catalog, "Кварц Свод");
        Add(north, 1, direct, 245, 375, 240);
        Add(north, 2, direct, 245, 375, 231);
        Add(north, 3, direct, 245, 375, 249);
        Add(north, 4, direct, 85, 375, 234);
        Add(north, 5, direct, 85, 375, 237);
        Add(north, 6, area, 110, 375, 246);
        Add(north, 7, area, 16, 375, 243);
        Add(north, 8, area, 85, 375, 228);
        Add(north, 9, area, 85, 375, 252);

        return pass with
        {
            Map = "works-1", DurationUs = 220_000_000, Contest = new(BattleKind.Endurance, 15),
            Budget = new(south.Side, 550),
            Actors = [.. actors], Vehicles = [.. vehicles],
            Goals = [.. pass.Goals.Select(g => new Goal(g.Side, new(390, 240), 24, FunctionKind.Drive,
                [.. actors.Where(a => a.Side == g.Side).Select(a => a.Vehicle)]))]
        };
    }

    private static Build Field(Catalog catalog, string name) =>
        catalog.Builds.First(b => b.Origin?.Name == name && b.Version == 1);

    private static Placement Place(ActorProfile actor, Build build, Point start, double heading) =>
        new(actor.Vehicle, build.Id, build.Version, new(start, heading)) { Side = actor.Side };
}
