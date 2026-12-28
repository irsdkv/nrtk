using Godot;
using static Nrtk.AtlasUi;

namespace Nrtk;

internal partial class EquipmentCatalog
{
    // Fitted and fully loaded limits before terrain and power constraints.
    internal static (double Fitted, double Full) SpeedLimits(Build build)
    {
        var limit = (build.Flight?.Wing ?? build.Flight?.Hover)?.Fast.Speed ??
            new AirValue(build.Drive.SpeedMps, build.Drive.FullSpeedMps ?? build.Drive.SpeedMps);
        var design = build.Design;
        double load = design.CapacityKg > 0 ? design.LoadKg / design.CapacityKg : 0;
        return (limit.At(load), limit.Full);
    }

    // Only original field presets have an authored cargo allowance and reference duty.
    // Mounted equipment is already included in their mass, but still loads the drive.
    private sealed class Specs(Build build)
    {
        private readonly AssemblyDesign design = build.Design;
        public readonly FieldPreset Preset = FieldCatalog.Find(build.Origin!.BuildId, build.Origin.Version)!;

        public string Mass => $"{design.MassKg(design.Root.Id):0.###}";
        public string Free => $"{Math.Max(0, design.CapacityKg - design.LoadKg):0.###} из {Preset.CapacityKg:g}";
        public string? Observation => Preset.Channels.Length == 0 ? null : $"{Preset.RangeM:g}";
        public string? Suppression => design.Parts.FirstOrDefault(p => p.Profile.Suppression != null)
            ?.Profile.Suppression?.RadiusM.ToString("g");
        public string? Trailer => design.Parts.FirstOrDefault(p => p.Parent == design.Root.Id && design.Towed(p.Id))
            is { } tow ? $"{design.MassKg(tow.Id):0.###}" : null;

        public string? Speed
        {
            get
            {
                if (design.Owner(FunctionKind.Drive) == null) return null;
                var (fitted, full) = SpeedLimits(build);
                return Preset.CapacityKg > 0 ? $"{fitted:0.##} → {full:0.##}" : $"{fitted:0.##}";
            }
        }
    }

    private int Summary(Specs stats, int top)
    {
        var p = stats.Preset;
        void Row(string value, bool bold = false)
        {
            int size = (bold ? Bold : Body).GetStringSize(value, fontSize: 15).X > 296 ? 14 : 15;
            Line(details, value, 20, top, 296, 22, size, bold ? Teal : Ink, bold);
            top += 22;
        }
        string frameName = EquipmentIndex.FrameName(p.Frame);
        string country = $"{p.Country} · {frameName}";
        if (Body.GetStringSize(country, fontSize: 14).X > 296)
        {
            Row(p.Country);
            Row(frameName);
        }
        else Row(country);
        if (stats.Trailer is { } trailer)
        {
            Row($"Машина {stats.Mass} кг · {p.Minutes} мин");
            Row($"Прицеп {trailer} кг · лимит не увеличен");
        }
        else Row($"Масса {stats.Mass} кг · {p.Minutes} мин");
        if (p.CapacityKg > 0) Row($"Свободно {stats.Free} кг на борту", true);
        if (stats.Speed is { } speed) Row($"До {speed} м/с" + (p.CapacityKg > 0 ? " при полной загрузке" : ""));
        if (p.Domain == FieldDomain.Device)
        {
            if (stats.Observation is { } observation) Row($"Обзор до {observation} м", true);
            if (stats.Suppression is { } suppression) Row($"Подавление до {suppression} м", true);
        }
        Place(details, new ColorRect { Color = Rule }, 20, top + 5, 296, 1);
        return top + 12;
    }
}
