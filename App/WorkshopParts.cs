using Godot;

namespace Nrtk;

public partial class Workshop
{
    private const string PartsFile = "parts-v1";
    private const string PartsSection = "КОНСТРУКТОР   /   МОИ КОМПЛЕКТУЮЩИЕ";

    private static PartCatalog ReadParts() =>
        LocalFile.Read(PartsFile) is { } json ? PartCatalog.Read(json) : new([]);

    private void SavePart()
    {
        if (!Clean()) return;
        var source = draft;
        string id = selected, name = Current.Profile.Name;
        ConfirmCopy(PartsSection, $"Сохранить «{name}»?",
            "Новая версия сохранит узел, его питание, каналы и нагрузки. Без вложенных частей и проводов. " +
            "Связь, движение и полёт задаются в сборке.", "Сохранить узел", () =>
            {
                var updated = ReadParts().Publish(source, id, name);
                LocalFile.Write(PartsFile, Scenario.Write(updated), json => PartCatalog.Read(json));
                Say($"Сохранена версия {updated.Parts[^1].Profile.Version} узла «{name}». Откройте «+ Модуль» → «Мои комплектующие».");
            });
    }

    private void PersonalParts(PopupMenu menu)
    {
        menu.AddSeparator();
        PartSnapshot[] parts;
        try { parts = ReadParts().Parts; }
        catch (Exception error)
        {
            menu.AddItem("Мои комплектующие · ошибка чтения", 0);
            Say($"Не удалось открыть комплектующие. {LocalFile.Explain(error)}", true);
            menu.SetItemDisabled(menu.ItemCount - 1, true);
            return;
        }
        if (parts.Length == 0)
        {
            menu.AddItem("Мои комплектующие · пусто", 0);
            menu.SetItemDisabled(menu.ItemCount - 1, true);
            return;
        }

        var saved = new PopupMenu { Name = "PersonalParts" };
        for (int i = 0; i < parts.Length; i++)
        {
            var profile = parts[i].Profile;
            string kind = NameOf(profile.Kind);
            string label = kind == profile.Name ? kind : $"{kind} · {profile.Name}";
            saved.AddItem($"{label} · в. {profile.Version}", i);
        }
        saved.IdPressed += i => ConfirmPart(parts[i]);
        menu.AddSubmenuNodeItem("Мои комплектующие", saved, 0);
    }

    private void ConfirmPart(PartSnapshot part)
    {
        var profile = part.Profile;
        ConfirmCopy(PartsSection, $"Добавить «{profile.Name}», в. {profile.Version}?",
            $"Масса {Kg(profile.MassKg)}. Каналов — {part.Sensors.Length}, нагрузок — {part.Loads.Length}. " +
            "Крепление, проводку и вложенные части задайте отдельно. Связь, движение и полёт зависят от сборки.",
            "Добавить рядом", () =>
            {
                var copy = part.Copy();
                AddPart(copy.Profile, (next, id) => copy.Bind(draft, next, id));
            });
    }
}
