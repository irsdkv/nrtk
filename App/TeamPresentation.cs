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
    public static TeamStyle For(string? side, IEnumerable<string>? knownSides = null)
    {
        if (string.IsNullOrEmpty(side))
            return new("Сторона неизвестна", "неизвестной стороны", "66716e", TeamMarker.Neutral);
        if (side == "Север") return Known(side, red: true);
        if (side == "Юг") return Known(side, red: false);
        if (knownSides == null || !knownSides.Contains(side))
            return new(side, side, "66716e", TeamMarker.Neutral);

        // The scenario has two teams. A built-in key keeps its style; otherwise
        // ordinal key order assigns distinct styles independently of goal/view order.
        string? other = knownSides.FirstOrDefault(key => key != side);
        bool red = other == null || other == "Юг" ||
            other != "Север" && StringComparer.Ordinal.Compare(side, other) < 0;
        return Known(side, red);
    }

    private static TeamStyle Known(string side, bool red) => new(Name(side), Genitive(side),
        red ? "b43e36" : "235b99", red ? TeamMarker.Circle : TeamMarker.Hexagon);

    public static string Name(string side) => TeamNames.Name(side);
    public static string Genitive(string side) => TeamNames.Genitive(side);
    public static string PlayerRole(string? side) => side == null ? "Исследователь" : Name(side);

    public static string ResolvePlayerSide(string requested, IEnumerable<string> existingKeys)
    {
        // An authored exact key takes precedence over a built-in display alias.
        var keys = existingKeys.ToArray();
        if (keys.Contains(requested)) return requested;
        string key = requested switch { "Красные" => "Север", "Синие" => "Юг", _ => requested };
        return keys.Contains(key) ? key : requested;
    }
}
