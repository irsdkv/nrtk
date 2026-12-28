namespace Nrtk;

public static class ContestPresets
{
    // Use the bundled pass and the workshop's supplied catalog, after resolving naming conflicts.
    public static Scenario Create(Scenario pass, Catalog catalog, BattleKind kind, string? playerSide)
    {
        var plan = pass with { PlayerSide = playerSide, EndWhen = pass.Actors[0].Side };
        return kind switch
        {
            BattleKind.Position => Position(plan, catalog),
            BattleKind.Elimination => Elimination(plan, catalog),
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

    private static Build Field(Catalog catalog, string name) =>
        catalog.Builds.First(b => b.Origin?.Name == name && b.Version == 1);

    private static Placement Place(ActorProfile actor, Build build, Point start, double heading) =>
        new(actor.Vehicle, build.Id, build.Version, new(start, heading)) { Side = actor.Side };
}
