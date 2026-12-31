namespace Nrtk;

static class EquipmentGuideChecks
{
    public static void Run()
    {
        var supplied = Scenario.Read<Catalog>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json")));
        var descriptions = FieldCatalog.All.Select(p => (Preset: p,
            Text: EquipmentGuide.Describe(FieldCatalog.Create(p), EquipmentSource.Field))).ToArray();
        Check.That(descriptions.Length == FieldCatalog.All.Count && descriptions.All(d =>
                d.Text.Length is > 80 and < 750 && !d.Text.Contains('\n') && !d.Text.Contains("На фото") &&
                !d.Text.Contains(':') && !d.Text.Contains(';')),
            "Every exact playable analog has one complete player paragraph, not a provenance excerpt or empty family.");
        foreach (var example in supplied.Builds)
            Check.That(EquipmentGuide.Describe(example, EquipmentSource.Example).Length > 100,
                $"A game example needs usable player copy: {example.Id} v{example.Version}.");

        Build Field(string id) => FieldCatalog.Create(FieldCatalog.All.First(p => p.SourceId == id));
        var alert = Field("sensor-ardronis-detect");
        var bearing = Field("sensor-hydra300");
        var area = Field("sensor-aartos-hawk-t1");
        Check.That(EquipmentGuide.Capabilities(alert).Contains("радиооповещение без направления") &&
                EquipmentGuide.Describe(alert, EquipmentSource.Field).Contains("не показывает направление или координаты") &&
                EquipmentGuide.Capabilities(bearing).Contains("направление на радиосигнал") &&
                EquipmentGuide.Capabilities(area).Contains("оценка района радиосигнала"),
            "A radio alert must not acquire a bearing or a location from the source name; all three radio results stay distinct.");
        var jammer = Field("sensor-pitbull-101");
        Check.That(EquipmentGuide.Capabilities(jammer).Contains("помехи радиосвязи") &&
                !EquipmentGuide.Capabilities(jammer).Any(s => s.Contains("обзор") || s.Contains("оповещение")),
            "The mandatory legacy sensor profile cannot give a pure jammer an observation capability.");
        var cargo = Field("bobr");
        Check.That(EquipmentGuide.Capabilities(cargo).Contains("перевозка груза") &&
                !EquipmentGuide.Capabilities(cargo).Any(s => s.Contains("действие") || s.Contains("сброс")),
            "A passive container is carriage, not a charge, a drop tool or an automatic stock transfer.");

        var changed = alert with { Id = "Моя изменённая версия", Sensors = [new(SensorChannel.Heat)] };
        string changedCopy = EquipmentGuide.Describe(changed, EquipmentSource.Published);
        Check.That(changedCopy.Contains("Тепловизор") && !changedCopy.Contains("радиооповещение") &&
                !changedCopy.Contains("передатчик") && changed.Origin == alert.Origin,
            "A saved copy with the same origin describes its currently working sensor rather than the original role.");
        var noPower = changed with
        {
            Design = changed.Design with
            {
                Connections = [.. changed.Design.Connections.Where(c => c.Service != Service.Power || c.To != "camera")]
            }
        };
        Check.That(!EquipmentGuide.Capabilities(noPower).Contains("тепловой обзор") &&
                EquipmentGuide.Describe(noPower, EquipmentSource.Draft).Contains("Часть оборудования не работает"),
            "A mounted but unpowered camera is not presented as a working tool in a draft.");
        var invalid = changed with { Sensors = [new(SensorChannel.Heat, Part: "missing")] };
        Check.That(EquipmentGuide.Describe(invalid, EquipmentSource.Draft).StartsWith("Сборка ещё не завершена.") &&
                EquipmentGuide.Capabilities(invalid).Length == 0,
            "An invalid draft remains inspectable without inventing readiness from its origin or appearance.");
        string difference = EquipmentGuide.Changes(alert, changed);
        Check.That(difference.Contains("Добавится тепловой обзор") &&
                difference.Contains("Исчезнет радиооповещение без направления"),
            "Before assignment the player sees the actual gain and the actual loss, not only numeric range.");

        var light = supplied.Get("Свет", 1);
        var screen = light with
        {
            Id = "Моя завеса",
            Effect = light.Effect with { Impact = light.Effect.Impact with { Zone = new(8_000_000, 0, .3) } }
        };
        Check.That(EquipmentGuide.Capabilities(screen).Contains("временная завеса") &&
                !EquipmentGuide.Capabilities(screen).Contains("временное освещение") &&
                !EquipmentGuide.Describe(screen, EquipmentSource.Published).Contains("Осветительный заряд"),
            "Changing a light into an obscuring effect must change the player explanation rather than retain an inherited promise.");

        var single = Field("air-vt40");
        var drops = Field("air-vampire");
        Check.That(EquipmentGuide.Capabilities(single).Contains("одноразовое действие") &&
                EquipmentGuide.Capabilities(drops).Contains("сброс предметов") &&
                EquipmentGuide.Describe(single, EquipmentSource.Field).Contains("аппарат расходуется"),
            "One-use craft and reusable carriers of separate drop items have different consequences.");
        Console.WriteLine($"Player guide coverage: {descriptions.Length} analogs in {FieldCatalog.All.DistinctBy(p => p.SourceId).Count()} families; {supplied.Builds.Length} game examples.");
    }
}
