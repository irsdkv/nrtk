namespace Nrtk;

public static partial class FieldCatalog
{
    private static AssemblyDesign Assemble(FieldPreset p, int output, string delivery, bool relay)
    {
        var template = AssemblyDesign.Standard();
        var parts = template.Parts.Where(part => part.Profile.Kind switch
        {
            PartKind.Drive => p.SpeedMps > 0,
            PartKind.Camera => p.Channels.Length > 0,
            PartKind.Payload => p.Charges > 0,
            PartKind.Generator => false,
            _ => true
        }).ToList();
        bool Keep(string id) => parts.Any(part => part.Id == id);
        var links = template.Connections.Where(link => Keep(link.From) && Keep(link.To)).ToList();
        if (p.Kit is KitKind.Jammer or KitKind.Combined or KitKind.Carrier)
        {
            bool cradle = p.Kit == KitKind.Carrier;
            string id = cradle ? "cradle" : "suppressor";
            var profile = PartTemplates.Create(PartKind.Module) with
            {
                LaunchCradle = cradle,
                Name = cradle ? "Узел отделения" : "Подавитель",
                Power = new(DemandWatts: cradle ? 1 : 12),
                Suppression = cradle ? null : new(1, p.Kit == KitKind.Jammer ? p.RangeM : p.RangeM * .5, .6)
            };
            parts.Add(new(id, profile, "hull", "deck", default));
            links.Add(new("battery", "out", id, "in", Service.Power));
            if (cradle) links.Add(new("controller", "bus", id, "bus", Service.Control));
        }

        // Wings, rotors and stand feet contribute to the full footprint. Only the central
        // deck supports equipment. Move its sockets and resize their loads together.
        var (deckLength, deckWidth) = p.Frame switch
        {
            FrameKind.Copter or FrameKind.Helicopter => (.42, .42),
            FrameKind.Wing or FrameKind.Vtol => (.68, .18),
            FrameKind.Handheld or FrameKind.Tripod or FrameKind.Mast or FrameKind.Array => (.52, .52),
            _ => (1d, 1d)
        };
        double x = p.LengthM / template.Root.Profile.LengthM, y = p.WidthM / template.Root.Profile.WidthM;
        double z = Math.Clamp(Math.Min(x, y), deckLength < 1 ? 0 : .2, 2);
        double hullHeight = p.Frame switch
        {
            FrameKind.Tripod or FrameKind.Mast or FrameKind.Array => p.LengthM * 1.5,
            FrameKind.Handheld => p.LengthM * .45,
            _ => template.Root.Profile.HeightM * z
        };
        // A helicopter drive includes the landing skids, mast and rotor. It alone
        // touches the ground. The cabin sits high enough for a load between the skids.
        bool helicopter = p.Frame == FrameKind.Helicopter;
        double driveHeight = p.SpeedMps == 0 ? 0 : helicopter ? 1.32 * z :
            p.Frame == FrameKind.Legs ? p.LengthM * .45 : template.Get("drive").Profile.HeightM * z;
        double cargoLength = p.LengthM * deckLength * .56, cargoWidth = p.WidthM * deckWidth * .72;
        double cargoHeight = .4 * z;
        double hullCenter = (helicopter ? cargoHeight + .07 * z : driveHeight) + hullHeight / 2;
        bool drop = p.Kit == KitKind.Drop;
        bool slide = drop || p.Kit is KitKind.Cargo or KitKind.Rescue;
        const double railHeight = .025;
        double deckLoadHeight = slide ? railHeight * z :
            (parts.FirstOrDefault(part => part.Mount == "deck")?.Profile.HeightM ?? template.Root.Profile.HeightM) * z;
        if (slide)
        {
            // The fixed rail shares the load's mounting foot. The stop clears the
            // full platform cylinder, including the rotor and skids on a helicopter.
            double reach = (double.Hypot(p.LengthM, p.WidthM) +
                double.Hypot(cargoLength, cargoWidth)) / 2 + .01;
            var rail = PartTemplates.Create(PartKind.Joint) with
            {
                Name = "Выдвижная платформа", HeightM = railHeight,
                Joint = new(JointAxis.Slide, 0, reach, .5, 30)
            };
            parts.Add(new("slide", rail, drop ? "payload" : "hull", drop ? "rack" : "deck", default));
            links.Add(new("battery", "out", "slide", "in", Service.Power));
            links.Add(new("controller", "bus", "slide", "bus", Service.Control));
        }
        double span = Math.Max(x, Math.Max(y, z));
        double mass = p.MassKg / parts.Sum(part => part.Profile.MassKg);
        Port Socket(Port port)
        {
            if (port.Services.Contains(Service.Power)) return port with { Watts = output };
            if (!port.Services.Contains(Service.Mount) || port.Direction == PortDirection.In) return port;
            if (slide && port.Id == "top")
                return port with
                {
                    Mode = "deck", At = new(0, 0, drop ? (cargoHeight + deckLoadHeight) / 2 :
                        (helicopter ? -1 : 1) * (cargoHeight - deckLoadHeight) / 2),
                    MaxKg = p.CapacityKg, MaxSizeM = 1.6 * span, Slots = drop ? p.Charges : 1
                };
            // Root sockets are relative to the hull centre. A module's own top socket
            // is relative to that module, independent of the stand below it.
            var at = port.At;
            Transform3 position = port.Id switch
            {
                "drive" => new(0, 0, helicopter ? driveHeight / 2 - hullCenter : -(hullHeight + driveHeight) / 2),
                "tow" or "top" or "rack" => new(at.X * x, at.Y * y, at.Z * z),
                "deck" => new(0, 0, (helicopter ? -1 : 1) * (hullHeight + deckLoadHeight) / 2),
                _ => new(at.X * x * deckLength, at.Y * y * deckWidth,
                    hullHeight / 2 + (at.Z - template.Root.Profile.HeightM / 2) * z, at.Yaw)
            };
            bool receiver = drop && port.Id == "payload";
            bool rack = receiver || port.Id is "deck" or "tow" or "rack" || port.Id == "top" && p.Kit == KitKind.Carrier;
            return port with
            {
                At = position, MaxSizeM = (receiver ? 6 : port.MaxSizeM) * span,
                MaxKg = port.MaxKg * mass + (rack ? p.CapacityKg : 0)
            };
        }
        // Fictional ground balance: an unloaded preset tolerates 1 m/s against a
        // fixed obstacle and loses a receiver at 6 m/s. Added load still raises
        // severity. Cargo keeps its own profile, including after separation.
        bool ground = p.Frame is FrameKind.Wheels or FrameKind.Tracks or FrameKind.Legs;
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var profile = part.Profile;
            if (drop && part.Id == "payload")
            {
                var rack = new Port("rack", "deck", [Service.Mount], PortDirection.Out,
                    new(0, 0, (profile.HeightM + railHeight) / 2), MaxKg: 1, MaxSizeM: 6);
                profile = profile with { Ports = [.. profile.Ports, rack] };
            }
            string name = profile.Kind switch
            {
                PartKind.Platform => p.Name,
                PartKind.Camera when p.Kit is KitKind.Detector or KitKind.Combined => "Блок обнаружения",
                PartKind.Radio when relay => "Ретранслятор",
                PartKind.Payload => delivery,
                _ => profile.Name
            };
            bool chassis = profile.Kind is PartKind.Platform or PartKind.Drive;
            parts[i] = part with
            {
                Local = profile.Kind == PartKind.Platform ? new(0, 0, hullCenter) : part.Local,
                Profile = profile with
                {
                    Name = name, MassKg = profile.MassKg * mass,
                    LengthM = profile.LengthM * x * (chassis ? 1 : deckLength),
                    WidthM = profile.WidthM * y * (chassis ? 1 : deckWidth),
                    HeightM = profile.Kind switch
                    {
                        PartKind.Platform => hullHeight, PartKind.Drive => driveHeight, _ => profile.HeightM * z
                    },
                    Ports = [.. profile.Ports.Select(Socket)],
                    Skin = profile.Kind == PartKind.Platform ? p.Skin : profile.Skin,
                    Power = profile.Kind == PartKind.Controller ? new(DemandWatts: 2) : profile.Power,
                    Resistance = ground ? profile.Resistance with
                    {
                        Contact = new(profile.Resistance.Durability / (35 * p.MassKg), p.MassKg)
                    } : profile.Resistance
                }
            };
        }

        // Removable equipment counts against the mount budget, but does not consume
        // the authored cargo allowance. A trailer has its own ground contact and mass.
        string[] included = [.. template.Included.Where(Keep)];
        if (slide && !drop) included = [.. included, "slide"];
        double fixedKg = parts.Where(part => included.Contains(part.Id)).Sum(part => part.Profile.MassKg);
        double fittedKg = parts.Where(part => !included.Contains(part.Id)).Sum(part => part.Profile.MassKg);
        if (drop)
        {
            // A single rail extends all remaining items. Space them so their individual
            // contact cylinders are disjoint, even after a neighbour has been released.
            double pitch = cargoLength / p.Charges;
            double side = Math.Min(.6 * pitch, cargoWidth);
            var item = PartTemplates.Create(PartKind.Cargo) with
            {
                Name = "Сбрасываемый груз", MassKg = p.CapacityKg * .6 / p.Charges,
                LengthM = side, WidthM = side, HeightM = cargoHeight
            };
            for (int i = 0; i < p.Charges; i++)
                parts.Add(new($"cargo-{i + 1}", item, "slide", "top",
                    new((i + .5) * pitch - cargoLength / 2, 0, 0), Cargo: true));
        }
        else if (p.Kit is KitKind.Cargo or KitKind.Rescue or KitKind.Tow)
        {
            bool trailer = p.Kit == KitKind.Tow;
            var cargo = PartTemplates.Create(PartKind.Cargo) with
            {
                Name = p.Kit switch { KitKind.Rescue => "Носилки", KitKind.Tow => "Прицеп", _ => "Контейнер" },
                MassKg = p.CapacityKg * .6, LengthM = cargoLength, WidthM = cargoWidth, HeightM = cargoHeight
            };
            parts.Add(new("cargo", cargo, trailer ? "hull" : "slide", trailer ? "tow" : "top", default, Cargo: true));
        }
        return new([.. parts], [.. links], included, fixedKg, fittedKg + p.CapacityKg);
    }
}
