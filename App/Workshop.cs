using Godot;

namespace Nrtk;

public partial class Workshop : Control
{
    public event Action? Closed;
    public event Action<Episode>? Started;

    private static readonly Color Ink = new("182c2d"), Muted = new("586a68"), Paper = new("fbfaf6"),
        Teal = new("006e70"), Red = new("b5482b"), Mint = new("a6e6cb"), Pale = new("e5ece6");
    private readonly Font bold = new FontVariation { BaseFont = ThemeDB.FallbackFont, VariationEmbolden = .65f };
    private readonly Tree tree = new() { HideRoot = true };
    private readonly AssemblyView view = new();
    private readonly Dictionary<string, TreeItem> rows = [];
    private LineEdit title = null!;
    private OptionButton library = null!, kind = null!, section = null!;
    private Label message = null!, total = null!, heading = null!;
    private ColorRect setup = null!;
    private Catalog supplied = null!, versions = null!, drafts = null!;
    private Scenario scenario = null!;
    private bool fromMap;
    private long? cutReturnUs;
    private Build draft = null!;
    private string? personalSeries;
    private bool confirmOriginal;
    private string selected = "";
    private AssemblyDesign Design => draft.Design;
    private Part Current => Design.Get(selected);
    private Build[] ReadyBuilds => [.. supplied.Builds, .. versions.Builds];
    private string PartName(string id) => WorkshopNames.Part(Design, id);
    private static string Caption(Build b) => $"{b.Id}  ·  в. {b.Version}";

    public void Initialize(string catalog, long? cut)
    {
        // Parent the controls before reading files so a rejected catalog frees the whole panel.
        Layout();
        supplied = Scenario.Read<Catalog>(catalog);
        scenario = Battle.ReadPreset("pass");
        cutReturnUs = cut;
        string? saved = LocalFile.Read("versions-v3");
        versions = ReadLibrary(saved ?? LocalFile.Read("versions-v2") ?? LocalFile.Read("versions"), true);
        drafts = ReadLibrary(LocalFile.Read("drafts-v3") ?? LocalFile.Read("drafts-v2") ?? LocalFile.Read("drafts"), false);
        bool renamed = saved == null && SeparateLegacySeries();
        ListBuilds();
        Edit(supplied.Builds[0]);
        if (renamed) Say("Имена и версии совпали с готовыми сборками. Ваши серии отмечены «моя сборка» в каталоге. Исходный файл сохранён без изменений.");
    }

    private bool SeparateLegacySeries()
    {
        var bundled = supplied.Builds.Select(b => (b.Id, b.Version)).ToHashSet();
        var used = ReadyBuilds.Concat(drafts.Builds).Select(b => b.Id).ToHashSet();
        var names = new Dictionary<string, string>();
        foreach (var b in versions.Builds)
        {
            if (!bundled.Contains((b.Id, b.Version)) || names.ContainsKey(b.Id)) continue;
            string name = $"{b.Id} (моя сборка)";
            for (int i = 2; !used.Add(name); i++) name = $"{b.Id} (моя сборка {i})";
            names.Add(b.Id, name);
        }
        for (int i = 0; i < versions.Builds.Length; i++)
        {
            var b = versions.Builds[i];
            if (names.TryGetValue(b.Id, out var name)) versions.Builds[i] = b with { Id = name };
        }
        return names.Count > 0;
    }

    private Catalog ReadLibrary(string? json, bool ready)
    {
        if (json == null) return new(supplied.Format, []);
        var catalog = Scenario.Read<Catalog>(json);
        if (catalog.Builds.DistinctBy(b => (b.Id, ready ? b.Version : 0)).Count() != catalog.Builds.Length)
            throw new InvalidDataException("Проверьте повторяющиеся имена черновиков или номера версий в каталоге.");
        foreach (var b in catalog.Builds)
        {
            if (b.RemoteNodes is { } kit && kit.Parts.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException($"Проверьте имена выносных узлов сборки «{b.Id}».");
            if (ready) b.Validate();
            else b.Design.Validate(false);
        }
        return catalog;
    }

    private void Layout()
    {
        Size = new(1160, 760);
        Place(new ColorRect { Color = Paper }, 0, 0, 1160, 760);
        Place(new ColorRect { Color = Ink }, 0, 0, 1160, 76);
        Place(Text("Конструктор", 22, Colors.White, true), 20, 14, 165, 46);
        title = Place(Field(""), 190, 20, 225, 36);
        title.TextChanged += _ => confirmOriginal = false;
        Place(Button("В черновики", () => Save(false), new("34494a")), 428, 19, 125, 38);
        Place(Button("Проверить", Check, new("34494a")), 561, 19, 110, 38);
        Place(Button("Сохранить версию", () => Save(true), Teal), 679, 19, 175, 38);
        Place(Button("Новый бой", () => Prepare(), Mint), 875, 19, 124, 38);
        Place(Button("К карте  ›", () => Closed?.Invoke(), new("34494a")), 1007, 19, 133, 38);

        Place(Text("КАТАЛОГ", 13, Muted, true), 20, 90, 210, 24);
        library = Place(Choice([]), 20, 118, 217, 34);
        library.MouseEntered += () => library.TooltipText = library.Text;
        Place(Button("Открыть", Open), 20, 160, 94, 34);
        Place(Button("+ Платформа", NewPlatform), 121, 160, 116, 34);
        Place(Text("СОСТАВ", 13, Muted, true), 20, 211, 212, 24);
        tree.AddThemeStyleboxOverride("panel", Box(new("edf1eb")));
        tree.AddThemeStyleboxOverride("selected", Box(Teal));
        tree.AddThemeStyleboxOverride("selected_focus", Box(Teal));
        tree.AddThemeColorOverride("font_color", Ink);
        tree.AddThemeColorOverride("font_selected_color", Colors.White);
        tree.AddThemeColorOverride("arrow_color", Ink);
        tree.AddThemeFontSizeOverride("font_size", 14);
        tree.AddThemeConstantOverride("v_separation", 7);
        tree.AddThemeConstantOverride("item_margin", 14);
        Place(tree, 20, 241, 217, 339);
        tree.ItemSelected += () =>
        {
            if (tree.GetSelected() is { } row) Select(row.GetMetadata(0).AsString());
        };
        kind = Place(Choice(Enum.GetValues<PartKind>().Skip(1).Select(NameOf)), 20, 593, 217, 34);
        kind.Select((int)PartKind.Module - 1);
        Place(Button("+ Добавить", AddPart), 20, 635, 109, 34);
        Place(Button("Удалить", RemovePart), 136, 635, 101, 34);

        Place(view, 256, 96, 529, 580);
        view.Selected += Select;
        view.Moved += (value, id) =>
        {
            if (!Clean()) { view.Present(draft, selected); return; }
            Replace(value, id);
            Say("Модуль перемещён. Проверьте соединения перед сохранением.");
        };
        heading = Place(Text("", 20, Ink, true), 805, 88, 335, 34);
        heading.ClipText = true;
        section = Place(Choice([]), 805, 129, 335, 34);
        section.ItemSelected += i =>
        {
            if (!Clean()) { section.Select(page); return; }
            ShowPage((int)i);
        };
        Place(scroll, 805, 176, 335, 443);
        scroll.AddChild(fields);
        apply = Place(Button("Применить", Apply, Teal), 805, 632, 175, 37);
        Place(Button("Сбросить поля", () =>
        {
            ShowPage(page, item);
            Say("Поля восстановлены из рабочей копии.");
        }), 988, 632, 152, 37);

        Place(new ColorRect { Color = Pale }, 0, 686, 1160, 74);
        total = Place(Text("", 15, Ink, true), 20, 695, 220, 53);
        message = Place(Text("", 15, Teal, true), 256, 690, 885, 65);
        message.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        setup = Place(new ColorRect { Color = Ink, Visible = false }, 0, 0, 1160, 760);
    }

    private void ListBuilds()
    {
        library.Clear();
        foreach (var b in ReadyBuilds) library.AddItem($"В. {b.Version}  ·  {b.Id}");
        foreach (var b in drafts.Builds) library.AddItem($"Черновик  ·  {b.Id}");
    }

    private void Open()
    {
        if (!Clean()) return;
        var ready = ReadyBuilds;
        Edit(ready.Concat(drafts.Builds).ElementAt(library.Selected));
        if (library.Selected < ready.Length || !supplied.Builds.Any(b => b.Id == draft.Id)) return;

        // Either library may already have been saved separately. Names alone cannot prove lineage.
        string prefix = $"{draft.Id} (моя сборка";
        bool Personal(string id) => id == prefix + ")" ||
            id.StartsWith(prefix + " ", StringComparison.Ordinal) && id.EndsWith(')') &&
            int.TryParse(id[(prefix.Length + 1)..^1], out int n) && n >= 2 && id == $"{prefix} {n})";
        var names = versions.Builds.Select(b => b.Id).Where(Personal).Distinct().ToArray();
        if (names.Length == 0) return;
        personalSeries = string.Join("», «", names);
        title.TooltipText = $"Личные серии в каталоге — «{personalSeries}».";
        Say($"Имя черновика совпадает с готовой сборкой «{draft.Id}». Введите вверху имя нужной личной серии — «{personalSeries}».", true);
    }

    private void NewPlatform()
    {
        if (!Clean()) return;
        Edit(supplied.Builds[0] with { Id = "Новая платформа", Design = AssemblyDesign.Standard() });
        title.GrabFocus();
        title.SelectAll();
    }

    private void Edit(Build build)
    {
        personalSeries = null;
        title.TooltipText = "Имя сборки. Измените его, чтобы создать отдельную серию версий.";
        title.Text = build.Id;
        Replace(build, build.Design.Root.Id, true);
        Say("Выберите часть в дереве или на модели. Правки сохраняются в новой версии.");
    }

    private void Replace(Build value, string id, bool fit = false)
    {
        bool same = selected == id && !fit;
        draft = value;
        selected = id;
        dirty = false;
        rows.Clear();
        tree.Clear();
        void Branch(TreeItem root, string? parent)
        {
            foreach (var part in Design.Parts.Where(p => p.Parent == parent))
            {
                var row = tree.CreateItem(root);
                rows.Add(part.Id, row);
                row.SetMetadata(0, part.Id);
                string mark = part.Cargo ? " · груз" : parent == null && part != Design.Root ? " · вне" : "";
                row.SetText(0, PartName(part.Id) + mark);
                row.SetTooltipText(0, $"{PartName(part.Id)}  ·  {WorkshopNames.Mount(part.Mount ?? "без крепления")}  ·  {part.Profile.MassKg:g} кг");
                Branch(row, part.Id);
            }
        }
        Branch(tree.CreateItem(), null);
        rows[id].Select(0);
        tree.ScrollToItem(rows[id]);
        total.Text = $"На борту   {Design.MassKg(Design.Root.Id):0.##} кг\nЧастей   {rows.Count}   ·   Связей   {Design.Connections.Length}";
        view.Present(draft, id, fit);
        Properties(same ? page : 0);
    }

    private void Select(string id)
    {
        if (id == selected) return;
        if (!Clean())
        {
            rows[selected].Select(0);
            view.Present(draft, selected);
            return;
        }
        selected = id;
        rows[id].UncollapseTree();
        rows[id].Select(0);
        tree.ScrollToItem(rows[id]);
        view.Present(draft, id);
        Properties(0);
        Say($"{PartName(selected)}   ·   {Current.Profile.MassKg:g} кг");
    }

    private void AddPart()
    {
        if (!Clean()) return;
        var type = (PartKind)(kind.Selected + 1);
        int number = 1;
        string id;
        do id = $"{type.ToString().ToLowerInvariant()}{number++}"; while (rows.ContainsKey(id));
        var p = PartTemplates.Create(type);
        double y = Design.Parts.Where(x => x.Parent == null).Max(x => x.Local.Y + x.Profile.WidthM / 2);
        var part = new Part(id, p, null, null, new(0, y + 0.5 + p.WidthM / 2, p.HeightM / 2));
        var design = Design with { Parts = [.. Design.Parts, part] };
        design.Validate(false);
        Replace(draft with { Design = design }, id, true);
        ShowPage(1);
        Say("Часть размещена рядом. Выберите крепление и примените привязку.");
    }

    private void RemovePart()
    {
        if (!Clean()) return;
        if (Current == Design.Root || Design.Parts.Any(p => p.Parent == selected))
        {
            Say("Нельзя удалить платформу или часть с установленными модулями.", true);
            return;
        }
        var remaining = Design.Parts.Where(p => p.Id != selected).ToArray();
        var design = Reweigh(remaining, Design.Included.Where(id => id != selected).ToArray()) with
        {
            Connections = Design.Connections.Where(c => c.From != selected && c.To != selected).ToArray()
        };
        design.Validate(false);
        Replace(draft with { Design = design }, design.Root.Id);
        Say("Часть и её соединения удалены из рабочей копии.");
    }

    private AssemblyDesign Reweigh(Part[] parts, string[] included) => Design with
    {
        Parts = parts, Included = included,
        ReferenceKg = parts.Where(p => included.Contains(p.Id)).Sum(p => p.Profile.MassKg)
    };

    private Build Candidate()
    {
        var name = title.Text.Trim();
        if (name.Length == 0) throw new ArgumentException("Задайте имя сборки.");
        int version = ReadyBuilds.Where(b => b.Id == name).Select(b => b.Version).DefaultIfEmpty().Max() + 1;
        return draft with { Id = name, Version = version };
    }

    private void Check()
    {
        if (!Clean()) return;
        Candidate().Validate();
        Say("Сборка прошла проверку. Сохраните версию для выбора в бою.");
    }

    private void Save(bool ready)
    {
        if (!Clean()) return;
        var next = Candidate();
        if (ready && personalSeries != null && next.Id == draft.Id && !confirmOriginal)
        {
            Say($"Чтобы продолжить серию «{draft.Id}», нажмите «Сохранить версию» ещё раз. Для личной серии введите её имя вверху — «{personalSeries}».", true);
            confirmOriginal = true;
            return;
        }
        Catalog updated;
        if (ready) updated = versions.Publish(next);
        else updated = drafts with { Builds = [.. drafts.Builds.Where(b => b.Id != next.Id), next] };
        LocalFile.Write(ready ? "versions-v3" : "drafts-v3", Scenario.Write(updated), json => ReadLibrary(json, ready));
        if (ready) versions = updated;
        else drafts = updated;
        ListBuilds();
        library.Select(ready ? ReadyBuilds.Length - 1 : library.ItemCount - 1);
        Say(ready ? $"Сохранена версия «{Caption(next)}». Она доступна в новом бою." :
            $"Сохранён черновик «{next.Id}». Чтобы взять его в бой, сохраните версию.");
    }

    // Both launch points use the same fixed assignments. Changing a version does
    // not change the actor, the goal or the initial placement for that slot.
    public void Prepare(string? currentMap = null)
    {
        fromMap = currentMap != null;
        if (!fromMap && !Clean()) return;
        foreach (var child in setup.GetChildren()) child.Free();
        var form = new VBoxContainer { Position = new(224, 93), Size = new(712, 574) };
        form.AddThemeConstantOverride("separation", 12);
        setup.AddChild(new ColorRect { Position = new(192, 62), Size = new(776, 636), Color = Paper });
        setup.AddChild(form);
        form.AddChild(Text("Новый бой", 25, Ink, true));
        form.AddChild(Text("Выберите готовый состав, карту и версии сборок. Назначения закреплены за машинами.", 15, Muted));

        var settings = new HBoxContainer();
        settings.AddThemeConstantOverride("separation", 16);
        form.AddChild(settings);
        var presets = Choice(["Наземный бой", "Земля и воздух", "Связь и обмен"]);
        presets.Name = "PresetChoice";
        presets.Select(fromMap ? 1 : 0);
        string[] maps = [Terrain.Id, Terrain.City, Terrain.Ruins];
        var map = Choice(maps.Select(id => new Terrain(id).Name));
        map.Name = "MapChoice";
        map.Select(Array.IndexOf(maps, currentMap ?? scenario.Map));
        foreach (var field in new[] { presets, map })
        {
            field.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            settings.AddChild(field);
        }

        var table = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        form.AddChild(table);
        var rows = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("h_separation", 18);
        rows.AddThemeConstantOverride("v_separation", 10);
        table.AddChild(rows);
        var error = Text("", 14, Red);
        error.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        error.CustomMinimumSize = new(0, 54);
        form.AddChild(error);

        var list = ReadyBuilds;
        var choices = new Dictionary<string, OptionButton>();
        Scenario template = scenario;
        var launch = Button("Открыть на паузе", Launch, Teal);
        void ShowRoster()
        {
            foreach (var child in rows.GetChildren()) child.Free();
            choices.Clear();
            launch.Disabled = true;
            error.Text = "";
            try
            {
                template = presets.Selected == 0 ? scenario : Battle.ReadPreset(presets.Selected == 1 ? "mixed" : "communications");
                rows.AddChild(Text("СТОРОНА   /   МАШИНА   /   АКТОР", 13, Muted, true));
                rows.AddChild(Text("СБОРКА   /   ВЕРСИЯ", 13, Muted, true));
                foreach (var actor in template.Actors)
                {
                    var v = template.Vehicles.Single(v => v.Vehicle == actor.Vehicle);
                    var label = Text($"{actor.Side}   /   {v.Vehicle}   /   {actor.Actor}", 15, Teal, true);
                    label.CustomMinimumSize = new(308, 34);
                    rows.AddChild(label);
                    var choice = Choice(list.Select(Caption));
                    choice.Name = $"Version{choices.Count}";
                    choice.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                    int index = Array.FindIndex(list, b => b.Id == v.BuildId && b.Version == v.Version);
                    if (!fromMap && presets.Selected == 0 && library.Selected >= 0 && library.Selected < list.Length)
                        index = library.Selected;
                    if (index < 0) throw new InvalidDataException($"Не найдена сборка для машины «{v.Vehicle}».");
                    choice.Select(index);
                    choice.TooltipText = $"По сценарию   ·   {v.BuildId}   ·   в. {v.Version}";
                    choice.ItemSelected += _ => { if (!launch.Disabled) error.Text = ""; };
                    rows.AddChild(choice);
                    choices.Add(v.Vehicle, choice);
                }
                table.ScrollVertical = 0;
                launch.Disabled = false;
            }
            catch (Exception ex) { error.Text = LocalFile.Explain(ex); }
        }

        presets.ItemSelected += _ => ShowRoster();
        map.ItemSelected += _ => { if (!launch.Disabled) error.Text = ""; };
        ShowRoster();
        var actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        actions.AddThemeConstantOverride("separation", 12);
        form.AddChild(actions);
        var hint = Text("Пробел — пауза   ·   1 — обзор, 2–9 — акторы   ·   ← → — машина", 14, Muted);
        hint.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(hint);
        actions.AddChild(Button("Отмена", () => CloseSetup()));
        actions.AddChild(launch);

        void Launch()
        {
            try
            {
                var vehicles = template.Vehicles.Select(v =>
                {
                    var build = list[choices[v.Vehicle].Selected];
                    return v with { BuildId = build.Id, Version = build.Version };
                }).ToArray();
                var battle = template with { Vehicles = vehicles, Map = maps[map.Selected] };
                var used = choices.Values.Select(c => list[c.Selected]).Distinct().ToArray();
                var next = Episode.Load(Scenario.Write(new Catalog(supplied.Format, used)), Scenario.Write(battle), cutReturnUs);
                CloseSetup(true);
                Started?.Invoke(next);
            }
            catch (Exception ex)
            {
                error.Text = LocalFile.Explain(ex) + "\nИсходные версии указаны в подсказках к сборкам.";
            }
        }
        foreach (var c in GetChildren().OfType<Control>()) c.Visible = c == setup;
        presets.GrabFocus();
    }

    private void CloseSetup(bool launched = false)
    {
        foreach (var c in GetChildren().OfType<Control>()) c.Visible = c != setup;
        if (fromMap && !launched) Closed?.Invoke();
    }

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (!Visible || input is not InputEventKey { Pressed: true, Keycode: Key.Escape }) return;
        if (setup.Visible) CloseSetup();
        else Closed?.Invoke();
        GetViewport().SetInputAsHandled();
    }

    private void Say(string text, bool error = false)
    {
        confirmOriginal = false;
        message.AddThemeColorOverride("font_color", error ? Red : Teal);
        message.Text = error ? WorkshopNames.Reason(Design, text) : text;
    }

    private T Place<T>(T control, int x, int y, int w, int h) where T : Control
    {
        control.Position = new(x, y);
        control.Size = new(w, h);
        AddChild(control);
        return control;
    }

    private static StyleBoxFlat Box(Color color)
    {
        var style = new StyleBoxFlat { BgColor = color, ContentMarginLeft = 8, ContentMarginRight = 8 };
        style.SetCornerRadiusAll(5);
        return style;
    }

    private Label Text(string text, int size, Color color, bool strong = false)
    {
        var label = new Label { Text = text, CustomMinimumSize = new(0, 21), VerticalAlignment = VerticalAlignment.Center };
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeFontSizeOverride("font_size", size);
        if (strong) label.AddThemeFontOverride("font", bold);
        return label;
    }

    private Button Button(string text, Action action, Color? fill = null)
    {
        var b = new Button { Text = text, CustomMinimumSize = new(0, 34) };
        b.AddThemeFontOverride("font", bold);
        b.AddThemeFontSizeOverride("font_size", 14);
        var bg = fill ?? Pale;
        var fg = bg == Ink || bg == Teal || bg == new Color("34494a") ? Colors.White : Ink;
        foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed" })
        {
            b.AddThemeStyleboxOverride(state, Box(state == "normal" ? bg : bg.Lerp(fg, .12f)));
            b.AddThemeColorOverride(state == "normal" ? "font_color" : $"font_{state}_color", fg);
        }
        b.AddThemeColorOverride("font_focus_color", fg);
        b.Pressed += () =>
        {
            try { action(); }
            catch (Exception error) { Say(LocalFile.Explain(error), true); }
        };
        return b;
    }

    private static LineEdit Field(string value)
    {
        var field = new LineEdit { Text = value, CustomMinimumSize = new(0, 32), SelectAllOnFocus = true };
        field.AddThemeStyleboxOverride("normal", Box(Colors.White));
        field.AddThemeColorOverride("font_color", Ink);
        field.AddThemeColorOverride("font_selected_color", Ink);
        field.AddThemeColorOverride("caret_color", Teal);
        field.AddThemeColorOverride("selection_color", Mint);
        field.AddThemeFontSizeOverride("font_size", 15);
        return field;
    }

    private static OptionButton Choice(IEnumerable<string> names)
    {
        var choice = new OptionButton
        {
            CustomMinimumSize = new(0, 34), FitToLongestItem = false, ClipText = true
        };
        foreach (var name in names) choice.AddItem(name);
        foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed" })
        {
            choice.AddThemeStyleboxOverride(state, Box(state == "normal" ? Pale : Mint));
            choice.AddThemeColorOverride(state == "normal" ? "font_color" : $"font_{state}_color", Ink);
        }
        choice.AddThemeColorOverride("font_focus_color", Ink);
        choice.AddThemeColorOverride("font_disabled_color", Muted);
        choice.AddThemeFontSizeOverride("font_size", 15);
        var popup = choice.GetPopup();
        popup.AddThemeStyleboxOverride("panel", Box(Ink));
        popup.AddThemeStyleboxOverride("hover", Box(Teal));
        popup.AddThemeColorOverride("font_color", Colors.White);
        popup.AddThemeFontSizeOverride("font_size", 15);
        choice.AddThemeConstantOverride("modulate_arrow", 1);
        return choice;
    }
}
