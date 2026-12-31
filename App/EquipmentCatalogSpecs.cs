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

    // Ready builds only. These are fitted limits and standard stock, before scenario overrides.
    internal static (double? SpeedMps, double? RangeM, long? Charges) Nominal(Build build)
    {
        var design = build.Design;
        double? speed = design.Owner(FunctionKind.Drive) is { } drive && design.Installed(drive.Id)
            ? SpeedLimits(build).Fitted : null;
        var functions = WorkshopAssessment.Inspect(build).Functions;
        double? range = build.Sensors.Where(s => functions.Any(f => f.Function == FunctionKind.Camera &&
                f.Part == build.SensorPart(s) && f.Problem == null))
            .Max(s => (double?)(s.RangeM ?? build.Camera.RangeMeters));
        var loads = build.PayloadOptions().Where(p => design.Installed(p.Part)).ToArray();
        return (speed, range, loads.Length == 0 ? null : loads.Sum(p => (long)p.Charges));
    }

    private int AssignmentTable(Control panel, CatalogTarget request, Build choice, Scenario plan, bool same, int top, List<string> notes)
    {
        var next = Nominal(choice);
        var current = same || request.Current == null ? default : Nominal(request.Current);
        void Row(string caption, string? before, string? after, bool heading = false)
        {
            Line(panel, caption, 0, top, 152, 22, 14, heading ? Muted : Ink, heading);
            void Value(string value, int x, int width, bool emphasis)
            {
                if ((emphasis ? Bold : Body).GetStringSize(value, fontSize: 15).X > width)
                {
                    notes.Add($"{caption} · {(emphasis ? "выбрано" : "сейчас")} · {value}");
                    value = "см. ниже";
                }
                Line(panel, value, x, top, width, 22, 15, emphasis ? Teal : Ink, emphasis)
                    .HorizontalAlignment = HorizontalAlignment.Right;
            }
            if (!same) Value(before ?? "—", 154, 74, false);
            Value(after ?? "—", same ? 154 : 234, same ? 160 : 80, true);
            top += 22;
        }

        Row(same ? "Уже назначено" : "Сравнение", "Сейчас", same ? "В плане" : "Выбрано", true);
        Row("Скорость до, м/с", current.SpeedMps?.ToString("0.##"), next.SpeedMps?.ToString("0.##"));
        Row("Обзор до, м", current.RangeM?.ToString("0.##"), next.RangeM?.ToString("0.##"));
        Row("Штатных зарядов", current.Charges?.ToString(), next.Charges?.ToString());
        try
        {
            var estimate = request.Estimate(choice, plan);
            long before = estimate.Before.Total, after = estimate.After.Total;
            long? remaining = estimate.After.Remaining;
            Row(request.Vehicle == null ? "При добавлении, кр." : "Цена в плане, кр.",
                estimate.Current?.ToString(), estimate.Selected.ToString());
            Row("Смета стороны, кр.", before.ToString(), after.ToString());
            if (remaining != null)
            {
                string message = remaining < 0 ? $"Не хватает {-remaining} кр. · лимит {estimate.After.Limit}" :
                    $"Остаток · {remaining} из {estimate.After.Limit} кр.";
                budget!.AddThemeColorOverride("font_color", remaining < 0 ? Rust : Teal);
                if (Bold.GetStringSize(message, fontSize: 15).X > budget.Size.X)
                {
                    notes.Add(message);
                    message = remaining < 0 ? "Бюджет превышен" : "В пределах бюджета";
                }
                budget.Text = message;
            }
        }
        catch (Exception e) when (e is InvalidDataException or ArithmeticException or ArgumentException)
        {
            Line(panel, "Нет расчёта стоимости · см. ниже", 0, top, 314, 24, 15, Rust, true);
            top += 24;
            notes.Add(e.Message);
        }
        return top;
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

    private static void Summary(Specs stats, Action<string, bool> show)
    {
        var p = stats.Preset;
        void Row(string value, bool bold = false) => show(value, bold);
        string frameName = EquipmentIndex.FrameName(p.Frame);
        string country = $"{p.Country} · {frameName}";
        if (Body.GetStringSize(country, fontSize: 14).X > 324)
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
    }
}
