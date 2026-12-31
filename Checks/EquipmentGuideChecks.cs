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

        var required = new PlacementAssessment(null, null, [])
            { GoalFunction = FunctionKind.Payload, GoalAvailableAtStart = false };
        string startup = EquipmentGuide.StartupConsequence(single, required)!;
        Check.That(startup.Contains(single.Design.Owner(FunctionKind.Payload)!.Profile.Name) &&
                startup.StartsWith("Для зачёта нужен рабочий инструмент") && !startup.Contains("не сможет") &&
                EquipmentGuide.StartupConsequence(single, required with { GoalAvailableAtStart = null }) == null &&
                EquipmentGuide.StartupConsequence(single, required with { GoalFunction = null }) == null &&
                EquipmentGuide.StartupConsequence(single, required with { GoalAvailableAtStart = true })!
                    .StartsWith("На старте работает"),
            "Both selection screens name the actual required tool and limit their verdict to known startup readiness, without predicting future success.");
        string absent = EquipmentGuide.StartupConsequence(cargo, required)!;
        Check.That(absent.Contains("нет орудия") && !absent.Contains("не работает") &&
                EquipmentGuide.GoalRequirement(cargo, required)!.Contains("орудие") &&
                EquipmentGuide.StartupSummary("Ход +   Обзор −") == "Привод +   Обзор −",
            "Missing equipment is absence, not a malfunction; the goal wording and startup mobility label cannot contradict the selected role.");
        var flyer = Field("air-matrice30");
        flyer = flyer with
        {
            Design = flyer.Design with
            {
                Connections = [.. flyer.Design.Connections.Where(c => c.Service != Service.Power || c.To != "camera")]
            }
        };
        Check.That(EquipmentGuide.Describe(flyer, EquipmentSource.Published).Contains("Может летать, но рабочий обзор сейчас недоступен") &&
                EquipmentGuide.Changes(supplied.Get("Гранит", 1), flyer).Contains("ход по земле"),
            "A camera-less or unpowered-camera aircraft keeps its working flight explanation, and replacing a ground machine distinguishes ground travel from flight.");
        Console.WriteLine($"Player guide coverage: {descriptions.Length} analogs in {FieldCatalog.All.DistinctBy(p => p.SourceId).Count()} families; {supplied.Builds.Length} game examples.");
        PreparationCards(supplied);
    }

    private static void PreparationCards(Catalog supplied)
    {
        var fields = FieldCatalog.All.Select(FieldCatalog.Create).ToArray();
        var paragraphs = fields.Concat(supplied.Builds).Select(b => (Build: b, Text: EquipmentGuide.PreparationUse(b))).ToArray();
        Check.That(paragraphs.All(p => p.Text.Length > 60 && !p.Text.Contains(':') && !p.Text.Contains(';') &&
            !p.Text.Contains('\n') && !p.Text.Contains("захват") && !p.Text.Contains("Роль не указана")),
            "Every prepared equipment class gets visible equipment identity and use, separate from scoring and actor role.");
        Build Named(string name) => fields.First(b => b.Origin!.Name == name);
        var galo = Named("Гало");
        string post = EquipmentGuide.PreparationUse(galo);
        var compound = galo with { Sensors = [.. Enum.GetValues<SensorChannel>().Select(c => new SensorProfile(c))] };
        compound.Validate();
        string compoundCopy = EquipmentGuide.PreparationUse(compound);
        Check.That(compoundCopy.Length <= 260 && compoundCopy.Contains("радиоприёмником") &&
            compoundCopy.Contains("район работающего передатчика") && compoundCopy.Contains("в том числе своей") &&
            post == "Неподвижный пост с радаром, камерой, тепловизором и подавителем. Помогает находить цели при слабом свете. Подавитель может мешать радиосвязи поблизости, в том числе своей.",
            "A valid many-channel custom build keeps its main tools, radio result and interference consequence compact while the ordinary combined post stays unchanged.");
        Console.WriteLine($"Prep custom compound {compoundCopy.Length} · {compoundCopy}");
        Check.That(post.Contains("радаром") && post.Contains("тепловизором") && post.Contains("радиосвяз") &&
            !post.Contains("Доложи") && !post.Contains("Альфа") && !post.Contains("пеленг") && post.Length <= 220,
            "The actual combined post explains both observation and radio interference without inventing an actor order or radio bearing.");
        var scout = Named("Пирит");
        var changed = scout with { Sensors = [new(SensorChannel.Radio, RadioFix: RadioFix.None)] };
        Check.That(EquipmentGuide.PreparationUse(changed).Contains("не показывает направление или координаты") &&
            !EquipmentGuide.PreparationUse(changed).Contains("тепловизором") && changed.Origin == scout.Origin,
            "A changed custom variant describes its installed receiver rather than its inherited scout loadout.");
        var unpowered = scout with { Design = scout.Design with { Connections = [.. scout.Design.Connections.Where(c =>
            c.Service != Service.Power || c.To != "camera")] } };
        Check.That(EquipmentGuide.PreparationUse(unpowered).Contains("наблюдение недоступно") &&
            EquipmentGuide.PreparationUse(Named("Щебень Лоток")).Contains("Сам по себе груз не пополняет запасы"),
            "A disconnected observation suite remains explained as hardware but is not presented as ready; a carried container is not stock transfer.");
        var weapon = Named("Опал Дозор");
        var placement = new Placement("Моя машина", weapon.Id, weapon.Version, default) { Charges = 0, Side = "Север" };
        var plan = Scenario.Read<Scenario>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "pass.json")))
            with { Vehicles = [placement], Actors = [], Goals = [] };
        var local = PlacementAssessment.Inspect(plan, placement, weapon, [weapon]);
        Check.That(local.EquipmentAtStart != null &&
            EquipmentGuide.PreparationUse(weapon, local.EquipmentAtStart).Contains("На старте нет зарядов") &&
            EquipmentGuide.PreparationUse(weapon, local.EquipmentAtStart).Contains("огневой поддержки"),
            "An empty startup weapon keeps its identity and combat purpose while clearly stating the actual limit.");
        Console.WriteLine($"Prep card copy: {paragraphs.Length} builds; max {paragraphs.Max(p => p.Text.Length)} chars; over220 {paragraphs.Count(p => p.Text.Length > 220)}.");
        foreach (var item in paragraphs.OrderByDescending(p => p.Text.Length).Take(3))
            Console.WriteLine($"Prep longest {item.Text.Length} · {item.Build.Origin?.Name ?? item.Build.Id} · {item.Text}");
        foreach (string name in new[] { "Гало", "Опал Дозор", "Пирит", "Пласт Бур", "Тон", "Стерх Т" })
        {
            string text = EquipmentGuide.PreparationUse(Named(name));
            Console.WriteLine($"Prep sample {text.Length} · {name} · {text}");
        }
    }
}
