namespace Nrtk;

public enum EquipmentSource { Field, Example, Published, Draft }

public sealed record EquipmentFamily(EquipmentSource Source, FieldDomain Domain, Build[] Variants);

public sealed class EquipmentIndex
{
    private readonly List<EquipmentFamily> families = [];

    public EquipmentIndex(Catalog supplied, Catalog versions, Catalog drafts)
    {
        // SourceId groups only original presets. A renamed copy still has an Origin,
        // but its specifications and availability belong to the player's own library.
        foreach (var group in supplied.Builds.Where(b => b.Origin != null).GroupBy(b => b.Origin!.SourceId))
            families.Add(new(EquipmentSource.Field, group.First().Origin!.Domain, [.. group]));
        AddSingles(supplied.Builds.Where(b => b.Origin == null), EquipmentSource.Example);
        AddSingles(versions.Builds, EquipmentSource.Published);
        AddSingles(drafts.Builds, EquipmentSource.Draft);
    }

    private void AddSingles(IEnumerable<Build> builds, EquipmentSource source)
    {
        foreach (var build in builds)
        {
            var domain = build.Flight != null ? FieldDomain.Air :
                build.Design.Owner(FunctionKind.Drive) != null ? FieldDomain.Ground : FieldDomain.Device;
            families.Add(new(source, domain, [build]));
        }
    }

    public IEnumerable<EquipmentFamily> Find(EquipmentSource source, FieldDomain? domain = null,
        string query = "", string? country = null)
    {
        string[] terms = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Matches(Build build)
        {
            var origin = build.Origin;
            if (country != null && origin?.Countries.Contains(country, StringComparer.OrdinalIgnoreCase) != true)
                return false;
            if (terms.Length == 0) return true;
            string frame = build.Appearance is { } appearance ? FrameName(appearance.Frame) : "";
            string alias = origin?.SourceId switch
            {
                "ripsaw" => "рипсо", "air-mavic3" => "мавик",
                _ => ""
            };
            string text = Normalize($"{build.Id} {origin?.SourceId} {origin?.Caption} {origin?.Country} {origin?.Role} {frame} {alias}");
            // A saved copy can keep the original appearance after its role has changed.
            var kit = source == EquipmentSource.Field ? build.Appearance?.Kit : null;
            bool MatchesRoleOrSensor(string term) => term.ToLowerInvariant() switch
            {
                "развед" or "разведка" or "разведчик" => kit == KitKind.Scout,
                "наблюдение" => kit is KitKind.Scout or KitKind.Detector or KitKind.Combined,
                "тепловизор" => HasHeatSensor(build),
                _ => false
            };
            return terms.All(term => text.Contains(term, StringComparison.OrdinalIgnoreCase) || MatchesRoleOrSensor(term));
        }

        // Shared titles such as "Wingman 103 / 105" match both siblings. Order by
        // exact variant words within that family, retaining authored order for ties.
        int VariantScore(Build build) => build.Origin?.Variant is { } variant
            ? Normalize(variant).Split(' ').Intersect(terms, StringComparer.OrdinalIgnoreCase).Count() : 0;

        foreach (var family in families)
        {
            if (family.Source != source || domain != null && family.Domain != domain) continue;
            if (terms.Length == 0 && country == null) yield return family;
            else
            {
                var matches = family.Variants.Where(Matches).ToArray();
                if (terms.Length > 0 && matches.Length > 1)
                    matches = matches.OrderByDescending(VariantScore).ToArray();
                if (matches.Length > 0) yield return family with { Variants = matches };
            }
        }
    }

    private static bool HasHeatSensor(Build build)
    {
        // Drafts may have an unbound channel. The implicit binding needs a sole provider.
        var cameras = build.Design.Providers(FunctionKind.Camera).ToArray();
        return build.Sensors.Any(s => s?.Channel == SensorChannel.Heat &&
            (s.Part != null || cameras.Length == 1) &&
            cameras.Any(c => c.Id == build.SensorPart(s) && build.Design.SensorPosition(c.Id)));
    }

    private static string Normalize(string text) => text.Replace('ё', 'е').Replace('Ё', 'Е');

    public static string FrameName(FrameKind kind) => kind switch
    {
        FrameKind.Wheels => "Колёсное шасси", FrameKind.Tracks => "Гусеничное шасси",
        FrameKind.Legs => "Шагающее шасси", FrameKind.Copter => "Коптер",
        FrameKind.Helicopter => "Вертолёт", FrameKind.Wing => "Самолёт",
        FrameKind.Vtol => "Самолёт вертикального взлёта", FrameKind.Handheld => "Переносной",
        FrameKind.Tripod => "Штатив", FrameKind.Mast => "Мачта",
        FrameKind.Array => "Антенная решётка", FrameKind.Trailer => "Прицеп",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
