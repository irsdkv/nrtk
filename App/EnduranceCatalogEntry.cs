namespace Nrtk;

internal enum EndurancePurpose { Weapons, Observation, Support, All }

// Browsing describes fitted hardware, not eligibility, mission scoring or a purchase.
internal sealed record EnduranceCatalogEntry(Build Build, bool Personal, string Role,
    bool Weapon, bool Observation, bool Support, long Price, string Brief)
{
    public string Name => NameOf(Build, Personal);
    public static string NameOf(Build build, bool personal) => personal ? build.Id : build.Origin?.Name ?? build.Id;
    public EndurancePurpose Preferred => Weapon ? EndurancePurpose.Weapons :
        Support ? EndurancePurpose.Support : Observation ? EndurancePurpose.Observation : EndurancePurpose.All;

    public bool Matches(EndurancePurpose purpose) => purpose switch
    {
        EndurancePurpose.Weapons => Weapon,
        EndurancePurpose.Observation => Observation && !Weapon,
        EndurancePurpose.Support => Support,
        _ => true
    };

    public static EnduranceCatalogEntry Inspect(Build build, bool personal)
    {
        var drawing = MapDrawing.From(build);
        bool Has(MapPayloadKind kinds) => (drawing.PayloadKinds & kinds) != 0;
        bool weapon = Has(MapPayloadKind.Point | MapPayloadKind.Area);
        bool observation = drawing.Channels.Length > 0;
        var installed = drawing.Parts.Where(p => p.Installed).ToArray();
        bool support = Has(MapPayloadKind.Clearance | MapPayloadKind.Light | MapPayloadKind.Obscurant) ||
            installed.Any(p => p.Suppression || p.LaunchCradle) ||
            build.Design.Parts.Any(p => p.Cargo && build.Design.OnBoard(p.Id)) ||
            drawing.RemoteParts.Length > 0 || !weapon && !observation;
        List<string> roles = [];
        if (Has(MapPayloadKind.SingleUse)) roles.Add("Одноразовый заряд");
        else if (Has(MapPayloadKind.Drop)) roles.Add("Сброс зарядов");
        else if (Has(MapPayloadKind.Area)) roles.Add("Огонь по площади");
        else if (Has(MapPayloadKind.Point)) roles.Add("Точечное орудие");
        if (Has(MapPayloadKind.Clearance)) roles.Add("Расчистка");
        if (Has(MapPayloadKind.Light)) roles.Add("Освещение");
        if (Has(MapPayloadKind.Obscurant)) roles.Add("Завеса");
        if (installed.Any(p => p.Suppression)) roles.Add("Подавитель");
        if (roles.Count == 0 && observation)
            roles.AddRange(drawing.Channels.Distinct().Select(c => c switch
            {
                SensorChannel.Visual => "Камера", SensorChannel.Heat => "Тепловизор",
                SensorChannel.Radar => "Радар", SensorChannel.Lidar => "Лидар",
                SensorChannel.Radio => "Радиоприёмник", SensorChannel.Sound => "Звуковой датчик",
                SensorChannel.Vibration => "Вибродатчик", SensorChannel.Rangefinder => "Дальномер",
                _ => throw new ArgumentOutOfRangeException(nameof(c))
            }).Take(2));
        if (roles.Count == 0) roles.Add(build.Design.Parts.Any(p => p.Cargo && build.Design.OnBoard(p.Id))
            ? "Перевозка груза" : "Подвижная платформа");
        return new(build, personal, string.Join(" + ", roles), weapon, observation, support,
            Prices.Quote(build).Total, EquipmentGuide.PreparationUse(build));
    }
}
