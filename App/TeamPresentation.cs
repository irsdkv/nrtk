namespace Nrtk;

internal enum TeamMarker { Neutral, Circle, Hexagon }

internal readonly record struct TeamStyle(string Name, string Genitive, string ColorHex, TeamMarker Marker)
{
    public string Symbol => Marker switch { TeamMarker.Circle => "●", TeamMarker.Hexagon => "⬢", _ => "◇" };
    public string Caption => $"{Symbol} {Name}";
}

// Presentation never changes the side keys used by saves, rights or observations.
internal static class TeamPresentation
{
    public static TeamStyle For(string? side) => side switch
    {
        "Север" => new("Красные", "Красных", "b43e36", TeamMarker.Circle),
        "Юг" => new("Синие", "Синих", "235b99", TeamMarker.Hexagon),
        null or "" => new("Сторона неизвестна", "неизвестной стороны", "66716e", TeamMarker.Neutral),
        _ => new(side, side, "66716e", TeamMarker.Neutral)
    };

    public static string Name(string side) => For(side).Name;
    public static string Genitive(string side) => For(side).Genitive;

    public static string ResolvePlayerSide(string requested, IEnumerable<string> existingKeys)
    {
        // An authored exact key takes precedence over a built-in display alias.
        var keys = existingKeys.ToArray();
        if (keys.Contains(requested)) return requested;
        string key = requested switch { "Красные" => "Север", "Синие" => "Юг", _ => requested };
        return keys.Contains(key) ? key : requested;
    }
}
