namespace Nrtk;

internal readonly partial record struct MapGlyph
{
    // These broad classes are explicitly present in an observation. Height,
    // source names and the unseen machine never refine the neutral contact sign.
    public static MapGlyph Contact(string type) => type switch
    {
        "Наземная платформа" or "Наземная платформа противника" => new(null, Domain.Ground, Tool.None),
        "Воздушная платформа" or "Воздушная платформа противника" => new(null, Domain.Air, Tool.None),
        "Станция" or "Станция противника" => new(null, Domain.Device, Tool.None),
        _ => new(null, Domain.Unknown, Tool.Unknown)
    };

    public static MapGlyph From(MapDrawing drawing)
    {
        var installed = drawing.Parts.Where(p => p.Installed).ToArray();
        bool drive = installed.Any(p => p.Functions.Contains(FunctionKind.Drive));
        var medium = drawing.Hover || drawing.Wing ? Domain.Air : drive ? Domain.Ground : Domain.Device;
        bool sensor = drawing.Channels.Length > 0 && installed.Any(p => p.Functions.Contains(FunctionKind.Camera));
        bool suppression = installed.Any(p => p.Suppression);
        var payload = drawing.PayloadKinds;
        bool Has(MapPayloadKind kind) => (payload & kind) != 0;

        // Equipment remains a type when empty or disabled. No resource, damage,
        // active emission or true-world state participates in this choice.
        Tool tool;
        if (Has(MapPayloadKind.Clearance)) tool = Tool.Engineer;
        else if (Has(MapPayloadKind.Drop)) tool = Tool.Drop;
        else if (Has(MapPayloadKind.Area)) tool = Tool.Area;
        else if (Has(MapPayloadKind.Point)) tool = Tool.Point;
        else if (Has(MapPayloadKind.Light)) tool = Tool.Light;
        else if (Has(MapPayloadKind.Obscurant)) tool = Tool.Screen;
        else if (installed.Any(p => p.LaunchCradle)) tool = Tool.Carrier;
        else if (drawing.Parts.Any(p => p.Towed)) tool = Tool.Tow;
        else if (drawing.Parts.Any(Carried)) tool = Tool.Cargo;
        else if (sensor) tool = medium == Domain.Device ? Tool.Sensor : Tool.Camera;
        else if (suppression) tool = Tool.Jammer;
        else if (medium == Domain.Device && (drawing.RemoteParts.Length > 0 ||
            installed.Any(p => p.Functions.Contains(FunctionKind.Radio)))) tool = Tool.Radio;
        else tool = Tool.None;
        return new(drawing.Appearance?.Frame, medium, tool, suppression);

        bool Carried(MapPart part)
        {
            if (part.Kind != PartKind.Cargo || part.Towed) return false;
            bool cargo = part.Cargo;
            for (int depth = 0; depth < drawing.Parts.Length; depth++)
            {
                if (part.Parent == null) return cargo && part.Kind == PartKind.Platform;
                part = drawing.Parts.First(p => p.Id == part.Parent);
                cargo |= part.Cargo;
            }
            return false;
        }
    }
}
