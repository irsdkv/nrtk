namespace Nrtk;

// Editable game profiles. Each call returns fresh ports and function selections.
public static class PartTemplates
{
    private static Port Socket(string id, string mode, Transform3 at, double kg, double size, bool fixedPart = false) =>
        new(id, mode, [Service.Mount], PortDirection.Out, at, MaxKg: kg, MaxSizeM: size,
            MaxYaw: fixedPart ? 0 : Math.PI, Releasable: !fixedPart);

    private static Port Plug(string mode) => new(mode, mode, [Service.Mount], PortDirection.In, default);

    public static PartProfile Create(PartKind kind)
    {
        Port power = new("in", "dc", [Service.Power], PortDirection.In, default, Watts: 600);
        Port output = new("out", "dc", [Service.Power], PortDirection.Out, default, 16, Watts: 600);
        Port bus = new("bus", "bus", [Service.Data, Service.Control], PortDirection.Both, default,
            32, BytesPerSecond: 4096);

        return kind switch
        {
            PartKind.Platform => new("Платформа", kind, 12, 1.6, 1.2, .30,
            [
                Socket("drive", "drive", new(0, 0, -.30), 12, 1.6, true),
                Socket("controller", "rail", new(.65, -.36, .25), 1, .35, true),
                Socket("front", "rail", new(.65, 0, .29), 2, .55),
                Socket("spare", "rail", new(.65, .36, .29), 2, .55),
                Socket("payload", "rail", new(0, 0, .40), 6, 1.6),
                Socket("radio", "rail", new(-.65, -.32, .31), 1, .5),
                Socket("battery", "battery", new(-.65, .18, .29), 8, .75),
                Socket("deck", "deck", new(0, -.86, .3), 10, 6),
                Socket("tow", "tow", new(-2, 0, -.25), 40, 2)
            ], [], "#506963"),
            PartKind.Drive => new("Движитель", kind, 7, 1.5, 1.1, .30,
                [Plug("drive"), power, bus], [FunctionKind.Drive], "#313B43"),
            PartKind.Controller => new("Контроллер", kind, 1, .24, .26, .2,
                [Plug("rail"), power, bus], [FunctionKind.Controller], "#52749A"),
            PartKind.Camera => new("Камера", kind, 1, .26, .25, .28,
                [Plug("rail"), power, bus], [FunctionKind.Camera], "#43B2B6"),
            PartKind.Payload => new("Орудие", kind, 4, 1, 1, .5,
                [Plug("rail"), power, bus], [FunctionKind.Payload], "#939C7E"),
            PartKind.Radio => new("Радиостанция", kind, 1, .23, .24, .32,
                [Plug("rail"), power, bus], [FunctionKind.Radio], "#BD8551"),
            PartKind.Battery => new("Батарея", kind, 4, .28, .6, .28,
                [Plug("battery"), power, output], [], "#9EAE56"),
            PartKind.Generator => new("Генератор", kind, 8, .8, .6, .6,
                [Plug("deck"), output], [], "#DBA343", "Заправка и осмотр"),
            PartKind.Converter => new("Преобразователь", kind, .5, .2, .2, .2,
                [Plug("rail"), power, output], [], "#A685BF"),
            PartKind.Joint => new("Поворотный узел", kind, 1, .3, .3, .3,
                [Plug("deck"), Socket("top", "rail", new(0, 0, .3), 5, 1.6), power, bus], [],
                "#A56859", Joint: new(JointAxis.Yaw, -Math.PI, Math.PI, 1, 18)),
            PartKind.Winch => new("Лебёдка", kind, 2, .35, .35, .3,
                [Plug("deck"), Socket("hook", "deck", new(0, -.7, -.35), 6, 1), power, bus], [],
                "#BA7456", Joint: new(JointAxis.Winch, 0, 2, .5, 30)),
            PartKind.Cargo => new("Груз", kind, 3, .45, .45, .4,
                [Plug("deck"), Plug("tow")], [], "#A18B6E", TowJoulesPerMeter: 24),
            PartKind.Module => new("Модуль", kind, 1, .4, .4, .3,
                [Plug("deck"), Socket("top", "rail", new(0, 0, .3), 4, 1.5), power, bus], []),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }
}

public sealed partial record AssemblyDesign
{
    public static AssemblyDesign Standard()
    {
        Part Mounted(string id, PartKind kind, string? mount = null) =>
            new(id, PartTemplates.Create(kind), "hull", mount ?? id, default);
        Part[] parts =
        [
            new("hull", PartTemplates.Create(PartKind.Platform), null, null, new(0, 0, .45)),
            Mounted("drive", PartKind.Drive), Mounted("controller", PartKind.Controller),
            Mounted("camera", PartKind.Camera, "front"), Mounted("payload", PartKind.Payload),
            Mounted("radio", PartKind.Radio), Mounted("battery", PartKind.Battery),
            new("generator", PartTemplates.Create(PartKind.Generator), null, null, new(0, 2, .3))
        ];

        var links = new List<Connection>();
        foreach (var part in parts.Where(p => p.Profile.Functions.Length != 0))
        {
            links.Add(new("battery", "out", part.Id, "in", Service.Power));
            if (part.Id == "controller") continue;
            links.Add(new("controller", "bus", part.Id, "bus", Service.Control));
            links.Add(new(part.Id, "bus", "controller", "bus", Service.Data));
            links.Add(new("controller", "bus", part.Id, "bus", Service.Data));
        }
        return new(parts, [.. links], ["hull", "drive", "controller"], 20, 20);
    }
}
