namespace Nrtk;

// Stored side keys also occur in authored data. Only the two built-in keys have display aliases.
public static class TeamNames
{
    public static string Name(string side) => side switch
    {
        "Север" => "Красные", "Юг" => "Синие", _ => side
    };

    public static string Genitive(string side) => side switch
    {
        "Север" => "Красных", "Юг" => "Синих", _ => side
    };
}
