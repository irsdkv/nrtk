using Godot;
using static Nrtk.AtlasUi;
using static Nrtk.EquipmentSource;

namespace Nrtk;

internal sealed record CatalogTarget(string Caption, Func<Build, PlacementAssessment> Assess,
    Action<Build> Assign, FieldDomain? Preferred, Placement? Vehicle, Build? Current, string? Duties,
    Func<Build, Scenario, AssignmentEstimate> Estimate);

internal partial class EquipmentCatalog : Control
{
    private const int PageSize = 6;
    private EquipmentIndex index = null!;
    private Action<Build, bool> edit = null!;
    private Action<Build>? prepare, components;
    private CatalogTarget? target;
    private Label? goal, budget;
    private OptionButton? scope;
    private LineEdit search = null!;
    private OptionButton country = null!, frame = null!;
    private Control menu = null!, grid = null!, details = null!, actions = null!;
    private EquipmentSource source;
    private FieldDomain? domain;
    private bool Preferred => scope?.Selected == 0;
    private EquipmentFamily[][] pages = [];
    private int page;
    private Build? explicitChoice;

    public void Present(Catalog supplied, Catalog versions, Catalog drafts, Action<AtlasPage> go,
        AtlasReturn? sessionReturn, Action<Build, bool> edit, Action back, CatalogTarget? target = null,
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

        Place(this, new ColorRect { Color = Paper }, 0, 0, 1160, 760);
        Place(this, Header(AtlasPage.Catalog, go, sessionReturn), 0, 0, 1160, 64);
        string title = target == null ? "Каталог техники" : $"Выбор сборки для «{target.Caption}»";
        var heading = Place(this, Heading(title, Display.GetStringSize(title, fontSize: 33).X > 650 ? 26 : 33),
            24, 73, 650, 46);
        heading.ClipText = true;
        heading.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        Label? searchHelp = null;
        if (target == null)
            searchHelp = Line(this, $"Игровые аналоги · образцов {index.Find(Field).Count()}, вариантов {FieldCatalog.All.Count}. Поиск по всем разделам каталога.",
                24, 119, 760, 28, 15, Muted);
        goal = target == null ? null : Line(this, "", 24, 119, 760, 28, 15, Muted);
        if (goal != null) goal.Name = "CatalogGoal";
        budget = target == null ? null : Line(this, "", 790, 119, 346, 28, 15, Teal, true);
        if (budget != null) budget.HorizontalAlignment = HorizontalAlignment.Right;

        scope = null;
        if (target?.Preferred is { } filter)
        {
            scope = Place(this, new OptionButton { Name = "TypeFilter", FitToLongestItem = false }, 684, 79, 192, 40);
            StyleChoice(scope);
            scope.AddItem(filter switch
            {
                FieldDomain.Ground => "Только наземная",
                FieldDomain.Air => "Только воздушная",
                _ => "Только без привода"
            });
            scope.AddItem("Все типы");
            scope.Select(focused == null || Kind(focus!) == filter ? 0 : 1);
            scope.ItemSelected += _ => Filter();
        }
        search = Place(this, new LineEdit
        {
            Name = "CatalogSearch", PlaceholderText = scope == null ? "Название, страна, роль или шасси" : "Поиск по каталогу…",
            ClearButtonEnabled = true, MaxLength = 100
        }, scope == null ? 790 : 888, 79, scope == null ? 266 : 168, 40);
        StyleField(search, 16, 12);
        search.TextChanged += _ => Filter();
        var voiceStatus = Place(this, new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore }, 24, 119, 760, 28);
        var voice = Place(this, new FieldVoiceRow(voiceStatus)
        {
            StatusVisible = visible => { if (GodotObject.IsInstanceValid(searchHelp ?? goal)) (searchHelp ?? goal)!.Visible = !visible; }
        }, 1064, 79, 72, 40);
        voice.Register(search, "Поиск по каталогу", () =>
        {
            var captured = index;
            var capturedTarget = this.target;
            var capturedSource = source;
            var capturedDomain = domain;
            return (() => ReferenceEquals(index, captured) && ReferenceEquals(this.target, capturedTarget) &&
                source == capturedSource && domain == capturedDomain, "Поиск по каталогу техники");
        });

        Place(this, new ColorRect { Color = Rule }, 225, 152, 1, 524);
        menu = Place(this, new Control(), 0, 0, 225, 512);
        menu.MouseFilter = MouseFilterEnum.Ignore;
        country = FilterList("Country", "Все страны", FieldCatalog.All.SelectMany(p => p.Countries)
            .Distinct().OrderBy(s => s, StringComparer.Create(new("ru-RU"), false)), 522);
        frame = FilterList("Frame", "Все типы шасси", Enum.GetValues<FrameKind>().Select(k =>
            k == FrameKind.Vtol ? "Самолёт · верт. взлёт" : EquipmentIndex.FrameName(k)), 568);
        Place(this, ActionButton("Сбросить фильтры", Reset, AtlasAction.Link), 24, 618, 192, 38).Name = "ResetFilters";
        Place(this, new ColorRect { Color = Rule }, 24, 688, 1112, 1);
        var previous = Place(this, ActionButton(target == null ? "←  Назад" : "←  К подготовке", back, AtlasAction.Link),
            24, 702, 145, 46);
        previous.Name = "CatalogBack";
        previous.Alignment = HorizontalAlignment.Left;
        grid = Place(this, new Control(), 240, 152, 516, 524);
        details = Place(this, new ColorRect { Color = Pale }, 772, 152, 364, 524);
        actions = Place(this, new Control(), 183, 695, 953, 60);
        Filter(focus);
    }

    private void ClearPreview(PlacementAssessment? placement = null)
    {
        Clear(details);
        Clear(actions);
        details.Visible = true;
        if (goal != null) goal.Text = placement?.GoalHint ?? "";
        if (budget != null) budget.Text = "";
    }

    // Rebuilds remove the pressed button. Leave persistent controls (search and filters) alone.
    private (string Name, bool Hidden)? FocusIn(params Control[] regions)
    {
        var owner = GetViewport().GuiGetFocusOwner();
        if (owner == null || !regions.Any(region => region.IsAncestorOf(owner))) return null;
        return (owner.Name, !owner.HasFocus(true));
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
        StyleChoice(choice);
        choice.AddItem(title);
        foreach (var option in options) choice.AddItem(option);
        choice.ItemSelected += _ => Filter();
        return Place(this, choice, 24, y, 192, 38);
    }

    private void Reset()
    {
        search.Text = "";
        country.Select(0);
        frame.Select(0);
        scope?.Select(1);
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
        bool Matches(Build build) => (!Preferred || Kind(build) == target!.Preferred) &&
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
        var tabFocus = FocusIn(menu);
        Clear(menu);
        void Tab(EquipmentSource shelf, FieldDomain? type, int y)
        {
            var active = shelf == source && type == domain;
            var button = ActionButton("", () => OpenSection(shelf, type), active ? AtlasAction.Selected : AtlasAction.Link);
            button.Name = type?.ToString() ?? shelf.ToString();
            Place(menu, button, 24, y, 192, 39);
            string title = shelf == Field ? Category(type) : Library(shelf);
            int count = entries[shelf].Count(f => type == null || f.Domain == type);
            button.AccessibilityName = $"{title} · {count}";
            if (active && tabFocus is { } old) button.GrabFocus(old.Hidden);
            Line(button, title, 9, 0, 149, 39, 14, active ? Deep : Ink, true);
            Line(button, count.ToString(), 158, 0, 27, 39, 14, Ink, true).HorizontalAlignment = HorizontalAlignment.Right;
        }
        Line(menu, "ОБРАЗЦЫ РАЗНЫХ СТРАН", 24, 149, 192, 25, 13, Muted, true);
        Tab(Field, null, 178);
        Tab(Field, FieldDomain.Ground, 219);
        Tab(Field, FieldDomain.Air, 260);
        Tab(Field, FieldDomain.Device, 301);
        Place(menu, new ColorRect { Color = Rule }, 24, 347, 192, 1);
        Line(menu, "ИГРА И МАСТЕРСКАЯ", 24, 353, 192, 25, 13, Muted, true);
        Tab(Example, null, 380);
        Tab(Published, null, 421);
        Tab(Draft, null, 462);
        Place(menu, new ColorRect { Color = Rule }, 24, 511, 192, 1);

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
        if (FocusIn(grid, details) is { } old) (scope as Control ?? search).GrabFocus(old.Hidden);
        Clear(grid);
        ClearPreview();
        details.Visible = Preferred;
        if (Preferred)
        {
            Line(details, "ФИЛЬТР ПО ТИПУ", 20, 16, 324, 26, 14, Muted, true);
            Line(details, scope!.Text, 20, 50, 324, 34, 20, Ink, true);
            Line(details, "Фильтр действует во всех разделах. Снимите его, чтобы искать среди других типов техники.",
                20, 94, 324, 100, 16, Ink).AutowrapMode = TextServer.AutowrapMode.WordSmart;
            Place(details, ActionButton("Показать все типы", () =>
            {
                scope.Select(1);
                Filter();
            }, AtlasAction.Secondary), 20, 202, 324, 42).Name = "ShowAll";
        }
        string section = source == Field ? Category(domain) : Library(source);
        Line(grid, section, 0, 0, 516, 28, 16, Ink, true);
        int total = entries.Values.Sum(shelf => shelf.Length);
        bool emptyLibrary = source is Draft or Published && !index.Find(source).Any();
        string query = search.Text.Trim();
        string message = $"«{query}» · найдено {total}";
        if (missingVersion) message = "Исходная версия недоступна";
        else if (total == 0) message = "Совпадений нет ни в одном разделе";
        else if (emptyLibrary) message = source == Draft ? "Черновиков пока нет" : "Сохранённых версий пока нет";
        else if (query.Length == 0 || Bold.GetStringSize(message, fontSize: 24).X > 508)
            message = $"Найдено в других разделах · {total}";
        Line(grid, message, 6, 62, 508, 44, 24, Ink, true);
        if (total == 0)
        {
            Line(grid, "Измените запрос или сбросьте фильтры.", 6, 114, 508, 34, 16, Muted);
            Place(grid, ActionButton("Сбросить и показать все аналоги", () =>
            {
                source = Field;
                domain = null;
                Reset();
            }, AtlasAction.Primary), 6, 166, 330, 42).Name = "ResetSearch";
            return;
        }

        string hint = missingVersion ? "Откройте раздел и выберите доступную версию." :
            !emptyLibrary ? $"В разделе «{section}» совпадений нет." :
            source == Draft ? "Откройте сборку в конструкторе и нажмите «В черновики»." :
            "Измените сборку и нажмите «Сохранить версию…».";
        Line(grid, hint, 6, 114, 508, 34, 16, Muted);
        int y = 166;
        void Link(EquipmentSource shelf, FieldDomain? type, int count)
        {
            string caption = shelf == Field ? Category(type) : Library(shelf);
            var button = ActionButton($"Открыть «{caption}»  ·  {count}   →", () => OpenSection(shelf, type),
                y == 166 ? AtlasAction.Primary : AtlasAction.Secondary);
            Place(grid, button, 6, y, 356, 42).Name = $"Matches{type?.ToString() ?? shelf.ToString()}";
            y += 52;
        }
        foreach (var group in entries[Field].GroupBy(f => f.Domain))
            Link(Field, group.Key, group.Count());
        foreach (var shelf in new[] { Example, Published, Draft })
            if (entries[shelf].Length > 0) Link(shelf, null, entries[shelf].Length);
    }
}
