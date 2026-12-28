using Godot;
using static Nrtk.AtlasUi;
using static Nrtk.EquipmentSource;

namespace Nrtk;

internal sealed record CatalogTarget(string Caption, Func<Build, PlacementAssessment> Assess,
    Action<Build> Assign, FieldDomain? Preferred = null);

internal partial class EquipmentCatalog : Control
{
    private const int PageSize = 6;
    private EquipmentIndex index = null!;
    private Action<Build, bool> edit = null!;
    private Action<Build>? prepare, components;
    private CatalogTarget? target;
    private Label? goal;
    private LineEdit search = null!;
    private OptionButton country = null!, frame = null!;
    private Control menu = null!, grid = null!, details = null!;
    private EquipmentSource source;
    private FieldDomain? domain;
    private bool preferred;
    private EquipmentFamily[][] pages = [];
    private int page;
    private Build? explicitChoice;

    public void Present(Catalog supplied, Catalog versions, Catalog drafts, Action<AtlasPage> go,
        bool hasSession, Action<Build, bool> edit, Action back, CatalogTarget? target = null,
        Build? focus = null, Action<Build>? prepare = null, Action<Build>? components = null)
    {
        Clear(this);
        Name = "EquipmentCatalog";
        Size = new(1160, 760);
        this.target = target;
        this.edit = edit;
        this.prepare = prepare;
        this.components = components;
        explicitChoice = null;
        index = new(supplied, versions, drafts);
        // A draft and a published version can share both identifiers. Only the
        // library's actual object identifies the entry requested by the opener.
        var focused = focus == null ? null : Enum.GetValues<EquipmentSource>().SelectMany(s => index.Find(s))
            .FirstOrDefault(f => f.Variants.Any(b => ReferenceEquals(b, focus)));
        source = focused?.Source ?? (target == null ? Field : Example);
        domain = source == Field ? focused?.Domain ?? FieldDomain.Ground : null;
        preferred = target?.Preferred is { } kind && (focused == null || Kind(focus!) == kind);

        Place(this, new ColorRect { Color = Paper }, 0, 0, 1160, 760);
        Place(this, Header(AtlasPage.Catalog, go, hasSession), 0, 0, 1160, 64);
        Place(this, Text("Каталог техники", 33, Ink), 24, 73, 408, 46).AddThemeFontOverride("font", Display);
        goal = null;
        if (target == null)
            Line(this, $"Игровые аналоги · образцов {index.Find(Field).Count()}, вариантов {FieldCatalog.All.Count}. Поиск по всем разделам каталога.",
                24, 117, 750, 28, 15, Muted);
        else
        {
            var participant = Line(this, $"Выбор для «{target.Caption}»", 24, 118, 368, 32, 16, Ink, true);
            participant.TooltipText = participant.Text;
            participant.MouseFilter = MouseFilterEnum.Pass;
            goal = Line(this, "", 408, 118, 728, 32, 15, Ink, true);
            goal.Name = "CatalogGoal";
            goal.MouseFilter = MouseFilterEnum.Pass;
            goal.HorizontalAlignment = HorizontalAlignment.Right;
        }
        search = Place(this, new LineEdit
        {
            Name = "CatalogSearch", PlaceholderText = "Название, страна, роль или шасси",
            ClearButtonEnabled = true, MaxLength = 100
        }, 790, target == null ? 86 : 74, 346, target == null ? 46 : 42);
        var style = new StyleBoxFlat { BgColor = White, BorderColor = Rule, ContentMarginLeft = 12, ContentMarginRight = 8 };
        style.SetCornerRadiusAll(5);
        style.SetBorderWidthAll(1);
        search.AddThemeStyleboxOverride("normal", style);
        search.AddThemeFontOverride("font", Body);
        search.AddThemeFontSizeOverride("font_size", 16);
        search.AddThemeColorOverride("font_color", Ink);
        search.AddThemeColorOverride("font_placeholder_color", Muted);
        search.AddThemeColorOverride("caret_color", Teal);
        search.AddThemeColorOverride("clear_button_color", Muted);
        search.AddThemeColorOverride("clear_button_color_pressed", Teal);
        search.AddThemeColorOverride("selection_color", Teal);
        search.AddThemeColorOverride("font_selected_color", White);
        search.TextChanged += _ => Filter();

        Place(this, new ColorRect { Color = Rule }, 239, 156, 1, 584);
        menu = Place(this, new Control(), 0, 0, 780, 515);
        menu.MouseFilter = MouseFilterEnum.Ignore;
        country = FilterList("Country", "Все страны", FieldCatalog.All.SelectMany(p => p.Countries)
            .Distinct().OrderBy(s => s, StringComparer.Create(new("ru-RU"), false)), 537);
        frame = FilterList("Frame", "Все типы шасси", Enum.GetValues<FrameKind>().Select(EquipmentIndex.FrameName), 583);
        Place(this, ActionButton("Сбросить фильтры", Reset, Paper, Teal), 20, 626, 207, 36).Name = "ResetFilters";
        Place(this, new ColorRect { Color = Rule }, 20, 673, 207, 1);
        var previous = Place(this, ActionButton(target == null ? "←  Назад" : "←  К подготовке", back, Paper, Teal),
            20, 686, 207, 42);
        previous.Name = "CatalogBack";
        previous.Alignment = HorizontalAlignment.Left;
        grid = Place(this, new Control(), 256, 156, 532, 584);
        details = Place(this, new ColorRect { Color = Pale }, 804, 156, 336, 584);
        Filter(focus);
    }

    private void ClearPreview(PlacementAssessment? placement = null)
    {
        Clear(details);
        if (goal == null) return;
        goal.Text = placement?.GoalHint ?? "";
        goal.TooltipText = placement == null ? "" : string.Join("\n", placement.Warnings);
    }

    private static void Clear(Control parent)
    {
        foreach (var child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    private static Label Line(Control parent, string text, int x, int y, int width, int height,
        int size, Color color, bool strong = false)
    {
        var label = Text(text, size, color, strong);
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        label.ClipText = true;
        return Place(parent, label, x, y, width, height);
    }

    private OptionButton FilterList(string id, string title, IEnumerable<string> options, int y)
    {
        var choice = new OptionButton { Name = id, FitToLongestItem = false, ClipText = true };
        Paint(choice, White, Ink);
        choice.AddThemeFontOverride("font", Body);
        choice.AddThemeFontSizeOverride("font_size", 15);
        choice.AddThemeConstantOverride("modulate_arrow", 1);
        choice.AddItem(title);
        foreach (var option in options) choice.AddItem(option);
        choice.ItemSelected += _ => Filter();
        return Place(this, choice, 20, y, 207, 38);
    }

    private void Reset()
    {
        search.Text = "";
        country.Select(0);
        frame.Select(0);
        preferred = false;
        Filter();
    }

    private static FieldDomain Kind(Build b) => b.Flight != null ? FieldDomain.Air :
        b.Design.Owner(FunctionKind.Drive) != null ? FieldDomain.Ground : FieldDomain.Device;

    private static string Category(FieldDomain? kind) => kind switch
    {
        FieldDomain.Ground => "Наземная техника", FieldDomain.Air => "Воздушная техника",
        FieldDomain.Device => "Наблюдение и связь", _ => "Все аналоги"
    };

    private static string Library(EquipmentSource source) => source switch
    {
        Example => "Игровые сборки", Published => "Мои версии", Draft => "Черновики", _ => "Игровой аналог"
    };

    private void OpenSection(EquipmentSource shelf, FieldDomain? type = null)
    {
        source = shelf;
        domain = type;
        Filter();
    }

    private IEnumerable<EquipmentFamily> Results(EquipmentSource shelf, string query)
    {
        bool Matches(Build build) => (!preferred || Kind(build) == target!.Preferred) &&
            (shelf != Field || frame.Selected <= 0 || build.Appearance?.Frame == (FrameKind)(frame.Selected - 1));
        string? origin = shelf == Field && country.Selected > 0 ? country.Text : null;
        foreach (var family in index.Find(shelf, query: query, country: origin))
        {
            var variants = family.Variants.Where(Matches).ToArray();
            if (variants.Length > 0) yield return family with { Variants = variants };
        }
    }

    private void Filter(Build? focus = null)
    {
        country.Visible = frame.Visible = source == Field;
        var entries = Enum.GetValues<EquipmentSource>().ToDictionary(s => s, s => Results(s, search.Text).ToArray());
        Clear(menu);
        if (target?.Preferred is { } kind)
        {
            void Mode(string caption, bool value, int x, int width)
            {
                var button = ActionButton(caption, () => { preferred = value; Filter(); },
                    preferred == value ? Deep : Pale, preferred == value ? White : Ink);
                Place(menu, button, x, 77, width, 38).Name = value ? "Preferred" : "ShowAll";
            }
            Mode(kind == FieldDomain.Device ? "Без привода" : Category(kind), true, 450, 190);
            Mode("Все типы", false, 644, 129);
        }
        void Tab(EquipmentSource shelf, FieldDomain? type, int y)
        {
            var active = shelf == source && type == domain;
            var color = active ? White : Ink;
            var button = ActionButton("", () => OpenSection(shelf, type), active ? Deep : Paper, color);
            button.Name = type?.ToString() ?? shelf.ToString();
            Place(menu, button, 20, y, 207, 42);
            Line(button, shelf == Field ? Category(type) : Library(shelf), 9, 0, 161, 42, 15, color, active);
            int count = entries[shelf].Count(f => type == null || f.Domain == type);
            Line(button, count.ToString(), 168, 0, 30, 42, 14, color, true).HorizontalAlignment = HorizontalAlignment.Right;
        }
        Line(menu, "ОБРАЗЦЫ РАЗНЫХ СТРАН", 25, 156, 200, 28, 13, Muted, true);
        Tab(Field, null, 187);
        Tab(Field, FieldDomain.Ground, 230);
        Tab(Field, FieldDomain.Air, 273);
        Tab(Field, FieldDomain.Device, 316);
        Place(menu, new ColorRect { Color = Rule }, 20, 367, 207, 1);
        Line(menu, "ИГРА И МАСТЕРСКАЯ", 25, 371, 200, 28, 13, Muted, true);
        Tab(Example, null, 399);
        Tab(Published, null, 442);
        Tab(Draft, null, 485);

        pages = entries[source].Where(f => domain == null || f.Domain == domain)
            .GroupBy(f => f.Domain).SelectMany(group => group.Chunk(PageSize)).ToArray();
        // The opener requires an exact build. A click survives only while it matches the filters.
        int found = Array.FindIndex(pages, p => p.Any(f => f.Variants.Any(b => ReferenceEquals(b, focus ?? explicitChoice))));
        if (found < 0) explicitChoice = null;
        page = Math.Max(0, found);
        if (pages.Length == 0 || focus != null && found < 0)
        {
            EmptySection(entries, focus != null);
            return;
        }
        Cards(focus ?? explicitChoice ?? pages[page][0].Variants[0]);
    }

    private void EmptySection(Dictionary<EquipmentSource, EquipmentFamily[]> entries, bool missingVersion)
    {
        Clear(grid);
        ClearPreview();
        string section = source == Field ? Category(domain) : Library(source);
        Line(grid, section, 0, 0, 524, 28, 16, Ink, true);
        int total = entries.Values.Sum(shelf => shelf.Length);
        bool emptyLibrary = source is Draft or Published && !index.Find(source).Any();
        string query = search.Text.Trim();
        string message = $"«{query}» · найдено {total}";
        if (missingVersion) message = "Исходная версия недоступна";
        else if (total == 0) message = "Совпадений нет ни в одном разделе";
        else if (emptyLibrary) message = source == Draft ? "Черновиков пока нет" : "Сохранённых версий пока нет";
        else if (query.Length == 0 || Bold.GetStringSize(message, fontSize: 24).X > 520)
            message = $"Найдено в других разделах · {total}";
        Line(grid, message, 6, 62, 520, 44, 24, Ink, true);
        if (total == 0)
        {
            Line(grid, "Измените запрос или сбросьте фильтры.", 6, 114, 520, 34, 16, Muted);
            Place(grid, ActionButton("Сбросить и показать все аналоги", () =>
            {
                source = Field;
                domain = null;
                Reset();
            }), 6, 166, 307, 42).Name = "ResetSearch";
            return;
        }

        string hint = missingVersion ? "Откройте раздел и выберите доступную версию." :
            !emptyLibrary ? $"В разделе «{section}» совпадений нет." :
            source == Draft ? "Откройте сборку в конструкторе и нажмите «В черновики»." :
            "В конструкторе нажмите «Сохранить версию для боя».";
        Line(grid, hint, 6, 114, 520, 34, 16, Muted);
        int y = 166;
        void Link(EquipmentSource shelf, FieldDomain? type, int count)
        {
            string caption = shelf == Field ? Category(type) : Library(shelf);
            var button = ActionButton($"Открыть «{caption}»  ·  {count}   →", () => OpenSection(shelf, type));
            Place(grid, button, 6, y, 356, 42).Name = $"Matches{type?.ToString() ?? shelf.ToString()}";
            y += 52;
        }
        foreach (var group in entries[Field].GroupBy(f => f.Domain))
            Link(Field, group.Key, group.Count());
        foreach (var shelf in new[] { Example, Published, Draft })
            if (entries[shelf].Length > 0) Link(shelf, null, entries[shelf].Length);
    }
}
