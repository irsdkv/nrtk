namespace Nrtk;

static class EquipmentLiveGuideChecks
{
    public static void Run()
    {
        var supplied = Scenario.Read<Catalog>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json")));
        var fields = FieldCatalog.All.Select(FieldCatalog.Create).ToArray();
        Build Named(string name) => fields.First(b => b.Origin!.Name == name);
        string Describe(Build build) => EquipmentGuide.LiveUse(MapDrawing.From(build));
        var copy = fields.Concat(supplied.Builds).Select(b => (Build: b, Text: Describe(b))).ToArray();
        Check.That(copy.All(p => p.Text.Split('.', StringSplitOptions.RemoveEmptyEntries).Length == 2 &&
            p.Text.Length is > 50 and < 200 && !p.Text.Contains(':') && !p.Text.Contains(';') &&
            !p.Text.Contains("зарядов") && !p.Text.Contains("На старте")),
            "Every live equipment class has two compact identity/use sentences without resource or readiness claims.");
        Check.That(EquipmentGuide.LiveUse(null) == "Тип машины пока неизвестен.",
            "Without an authorized drawing the HUD cannot invent an equipment role.");
        string galo = Describe(Named("Гало"));
        Check.That(galo.Contains("Неподвижный пост") && galo.Contains("радаром") &&
            galo.Contains("тепловизором") && galo.Contains("радиопомехи") && !galo.Contains("Альфа"),
            "A combined post explains observation and interference without an actor order or hidden live state.");
        var combat = Named("Опал Дозор");
        Check.That(Describe(combat).Contains("Четвероногая боевая машина") &&
            Describe(combat) == Describe(combat with { Assembly = combat.Assembly with { Charges = 0 } }),
            "Weapon identity is independent of current ammunition; the HUD displays ammunition separately.");
        var scout = Named("Пирит");
        var receiver = scout with { Sensors = [new(SensorChannel.Radio, RadioFix: RadioFix.None)] };
        Check.That(Describe(scout).Contains("разведывательная машина") && !Describe(scout).Contains("орудием") &&
            Describe(receiver).Contains("радиопередачи") && !Describe(receiver).Contains("тепловизором") &&
            !Describe(receiver).Contains("координат") && receiver.Origin == scout.Origin,
            "The disclosed installed model determines role; an inherited name never supplies sensors or a radio location.");
        var shortCopy = fields.Concat(supplied.Builds).Select(b => EquipmentGuide.LiveUse(MapDrawing.From(b), compact: true)).ToArray();
        Check.That(shortCopy.All(t => t.EndsWith('.') && t.Count(c => c == '.') == 1 && t.Length < 120 &&
            !t.Contains("Заряды:") && !t.Contains("Батарея:")),
            "The short card keeps one complete platform/use sentence, separate from live resources.");
        Check.That(EquipmentGuide.LiveUse(MapDrawing.From(Named("Гало")), compact: true).Contains("Неподвижный пост") &&
            EquipmentGuide.LiveUse(MapDrawing.From(Named("Гало")), compact: true).Contains("радиопомехи") &&
            EquipmentGuide.LiveUse(MapDrawing.From(combat), compact: true).Contains("огневой поддержки"),
            "Short copy retains the actual post/combat role while full equipment details remain unchanged.");
        Console.WriteLine($"Short live card: {shortCopy.Length} builds; max {shortCopy.Max(t => t.Length)} chars.");
        Console.WriteLine($"Live card copy: {copy.Length} builds; max {copy.Max(p => p.Text.Length)} chars; over140 {copy.Count(p => p.Text.Length > 140)}.");
        foreach (var item in copy.OrderByDescending(p => p.Text.Length).Take(3))
            Console.WriteLine($"Live longest {item.Text.Length} · {item.Build.Origin?.Name ?? item.Build.Id} · {item.Text}");
        foreach (string name in new[] { "Гало", "Опал Дозор", "Пирит", "Пласт Бур", "Тон", "Стерх Т" })
        {
            string text = Describe(Named(name));
            Console.WriteLine($"Live sample {text.Length} · {name} · {text}");
        }
    }
}
