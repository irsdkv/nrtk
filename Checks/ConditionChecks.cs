namespace Nrtk;

static class ConditionChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var north = Scenario.Read<Scenario>(Read("pass.json")).Vehicles[0];
        var build = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1);
        BattleUnit Place(params PartCondition[] conditions) =>
            new("Север", north with { Charges = 1, Conditions = conditions }, build, new Terrain());
        var unit = Place(new("drive", 1, 4_000_000), new("generator", FuelMl: .5m), new("battery", EnergyUj: 250_000));
        var power = unit.Equipment.Capture();
        Check.That(power.RemainingUj["battery"] == 250_000 && power.RemainingUj["generator"] == 50_000_000 &&
            power.Charges == 1 && unit.Payload.Capture().Parts["drive"].Durability == 1 &&
            !unit.Payload.Operational("drive"), "Condition overrides apply to the chosen instance.");
        foreach (var invalid in new PartCondition[][] {
            [new("drive", EnergyUj: 100)], [new("generator", FuelMl: 21)], [new("battery", EnergyUj: -1)],
            [new("drive", 0, 10)], [new("drive"), new("drive")], [new("unknown")] })
        {
            try { Place(invalid); }
            catch (InvalidDataException) { continue; }
            throw new Exception("An invalid initial condition was accepted.");
        }
    }
}
