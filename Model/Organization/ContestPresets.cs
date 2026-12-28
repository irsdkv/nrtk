namespace Nrtk;

public static class ContestPresets
{
    // Use the bundled pass and the workshop's supplied catalog, after resolving naming conflicts.
    public static Scenario Create(Scenario pass, Catalog catalog, BattleKind kind, string? playerSide)
    {
        if (kind != BattleKind.Position) throw new ArgumentOutOfRangeException(nameof(kind));
        var north = pass.Actors[0];
        var south = pass.Actors[1];
        var center = new Point(80, 80);
        return pass with
        {
            PlayerSide = playerSide, DurationUs = 75_000_000, EndWhen = north.Side,
            Contest = new(kind, 15),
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

    private static Build Field(Catalog catalog, string name) =>
        catalog.Builds.First(b => b.Origin?.Name == name && b.Version == 1);

    private static Placement Place(ActorProfile actor, Build build, Point start, double heading) =>
        new(actor.Vehicle, build.Id, build.Version, new(start, heading)) { Side = actor.Side };
}
