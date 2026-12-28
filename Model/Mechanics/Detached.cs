namespace Nrtk;

public sealed record DetachedPart(string Id, string Name, PartKind Kind, string Skin, Obstacle Body);

public sealed partial class Episode
{
    public DetachedPart[] Detached(string vehicle)
    {
        if (PlayerSide != null) throw new InvalidOperationException("Положение отделённых частей доступно исследователю.");
        var unit = Unit(vehicle);
        return unit.PartsOnMap ? unit.Mechanics.Detached() : [];
    }
}
