namespace Nrtk;

internal static class WorkshopNames
{
    public static string Mount(AssemblyDesign design, Part part) => part.Parent is string parent
        ? Mount(design.Get(parent), design.PortOf(parent, part.Mount!)) : "без крепления";

    public static string Mount(Part parent, Port port) =>
        PartSkin.SideDeck(parent, port) ? "Боковая площадка" : Mount(port.Id);

    public static string Mount(string id) => id switch
    {
        "drive" => "ходовая часть", "controller" => "контроллер", "front" => "переднее",
        "spare" => "запасное", "payload" => "центральное", "radio" => "радиостанция",
        "battery" => "батарея", "deck" => "площадка", "tow" => "сцепка",
        "top" => "верхнее", "hook" => "подвес", "lift" => "подъёмное", _ => id
    };

    public static string Part(AssemblyDesign design, string id)
    {
        string name = design.Get(id).Profile.Name;
        return design.Parts.Any(p => p.Id != id && p.Profile.Name == name) ? $"{name} · {id}" : name;
    }

    public static string Reason(AssemblyDesign design, string message)
    {
        foreach (var part in design.Parts)
        {
            string name = Part(design, part.Id);
            message = message.Replace($"«{part.Id}»", $"«{name}»");
            foreach (var port in part.Profile.Ports)
                message = message.Replace($"«{part.Id}/{port.Id}»", $"«{name} / {Mount(part, port)}»");
        }
        return message;
    }
}
