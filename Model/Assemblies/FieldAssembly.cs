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
                Name = cradle ? "Узел отделения" : "Подавитель",
                Power = new(DemandWatts: cradle ? 1 : 12),
                Suppression = cradle ? null : new(1, p.Kit == KitKind.Jammer ? p.RangeM : p.RangeM * .5, .6)
            };
            parts.Add(new(id, profile, "hull", "deck", default));
            links.Add(new("battery", "out", id, "in", Service.Power));
            if (cradle) links.Add(new("controller", "bus", id, "bus", Service.Control));
        }

        // Keep plug compatibility, local positions and mount clearances in the same scale.
        double x = p.LengthM / template.Root.Profile.LengthM, y = p.WidthM / template.Root.Profile.WidthM;
        double z = Math.Clamp(Math.Min(x, y), .2, 2);
        double span = Math.Max(x, Math.Max(y, z));
        double mass = p.MassKg / parts.Sum(part => part.Profile.MassKg);
        Transform3 Scale(Transform3 at) => new(at.X * x, at.Y * y, at.Z * z, at.Yaw);
        Port Socket(Port port)
        {
            if (port.Services.Contains(Service.Power)) return port with { Watts = output };
            if (!port.Services.Contains(Service.Mount) || port.Direction == PortDirection.In) return port;
            var at = port.Id == "deck" ? new Transform3(0, 0, .4) : port.At;
            bool rack = port.Id is "deck" or "tow" || port.Id == "top" && p.Kit == KitKind.Carrier;
            return port with
            {
                At = Scale(at), MaxSizeM = port.MaxSizeM * span,
                MaxKg = port.MaxKg * mass + (rack ? p.CapacityKg : 0)
            };
        }
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var profile = part.Profile;
            string name = profile.Kind switch
            {
                PartKind.Platform => p.Name,
                PartKind.Camera when p.Kit is KitKind.Detector or KitKind.Combined => "Блок обнаружения",
                PartKind.Radio when relay => "Ретранслятор",
                PartKind.Payload => delivery,
                _ => profile.Name
            };
            parts[i] = part with
            {
                Local = Scale(part.Local),
                Profile = profile with
                {
                    Name = name, MassKg = profile.MassKg * mass, LengthM = profile.LengthM * x,
                    WidthM = profile.WidthM * y, HeightM = profile.HeightM * z,
                    Ports = [.. profile.Ports.Select(Socket)],
                    Skin = profile.Kind == PartKind.Platform ? p.Skin : profile.Skin,
                    Power = profile.Kind == PartKind.Controller ? new(DemandWatts: 2) : profile.Power
                }
            };
        }

        // Removable equipment counts against the mount budget, but does not consume
        // the authored cargo allowance. A trailer has its own ground contact and mass.
        string[] included = [.. template.Included.Where(Keep)];
        double fixedKg = parts.Where(part => included.Contains(part.Id)).Sum(part => part.Profile.MassKg);
        double fittedKg = parts.Where(part => !included.Contains(part.Id)).Sum(part => part.Profile.MassKg);
        if (p.Kit is KitKind.Cargo or KitKind.Rescue or KitKind.Tow)
        {
            bool trailer = p.Kit == KitKind.Tow;
            var cargo = PartTemplates.Create(PartKind.Cargo) with
            {
                Name = p.Kit switch { KitKind.Rescue => "Носилки", KitKind.Tow => "Прицеп", _ => "Контейнер" },
                MassKg = p.CapacityKg * .6, LengthM = p.LengthM * .56, WidthM = p.WidthM * .72, HeightM = .4 * z
            };
            parts.Add(new("cargo", cargo, "hull", trailer ? "tow" : "deck", default, Cargo: true));
        }
        return new([.. parts], [.. links], included, fixedKg, fittedKg + p.CapacityKg);
    }
}
