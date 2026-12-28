using Godot;

namespace Nrtk;

public partial class Workshop : Control
{
    internal event Action<AtlasPage>? Closed;
    public event Action<Episode, Dictionary<string, LocalProgram>>? Started;

    private static readonly Color Ink = new("182c2d"), Muted = new("586a68"), Paper = new("fbfaf6"),
        Teal = new("006e70"), Red = new("b5482b"), Mint = new("a6e6cb"), Pale = new("e5ece6");
    private readonly Font bold = new FontVariation { BaseFont = ThemeDB.FallbackFont, VariationEmbolden = .65f };
    private readonly Tree tree = new() { HideRoot = true };
    private readonly AssemblyView view = new();
    private readonly Dictionary<string, TreeItem> rows = [];
    private LineEdit title = null!;
    private OptionButton section = null!;
    private Label message = null!, heading = null!;
    private const string VersionsFile = "versions-v4", DraftsFile = "drafts-v4";
    private Catalog supplied = null!, versions = null!, drafts = null!;
    private long? cutReturnUs;
    private Build draft = null!, baseline = null!;
    private string? personalSeries;
    private string selected = "";
    private AssemblyDesign Design => draft.Design;
    private Part Current => Design.Get(selected);
    private ExampleRename? campaignRename;
    private Build[] ReadyBuilds => [.. supplied.Builds, .. versions.Builds];
    private string PartName(string id) => WorkshopNames.Part(Design, id);
    private static string Caption(Build b) => $"{b.Id}  ·  в. {b.Version}";

    public void Initialize(string catalog, long? cut)
    {
        // Parent the controls before reading files so a rejected catalog frees the whole panel.
        Size = new(1160, 760);
        AddChild(bench);
        AddChild(setup);
        AddChild(catalogPage);
        AddChild(modes);
        Layout();
        supplied = Scenario.Read<Catalog>(catalog);
        cutReturnUs = cut;
        // Older readers reject new profile fields. Leave their files untouched even on first save.
        string? saved = LocalFile.Read(VersionsFile) ?? LocalFile.Read("versions-v3");
        versions = ReadLibrary(saved ?? LocalFile.Read("versions-v2") ?? LocalFile.Read("versions"), true);
        drafts = ReadLibrary(LocalFile.Read(DraftsFile) ?? LocalFile.Read("drafts-v3") ??
            LocalFile.Read("drafts-v2") ?? LocalFile.Read("drafts"), false);
        (supplied, campaignRename) = FieldCatalog.ProjectCampaign(supplied, versions);
        bool renamed = saved == null && SeparateLegacySeries();
        supplied = FieldCatalog.Extend(supplied, versions);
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

    private bool HasWorkshopChanges => trial != null || dirty || !ReferenceEquals(draft, baseline) || title.Text != baseline.Id;

    private bool CancelWorkshopStep()
    {
        if (trial != null) CancelTrial();
        else if (editor.Visible) CloseDetails();
        else return false;
        return true;
    }

    private void NewPlatform() => ConfirmDiscard(() =>
    {
        Edit(supplied.Builds[0] with { Id = "Новая платформа", Design = AssemblyDesign.Standard() });
        title.GrabFocus();
        title.SelectAll();
    });

    private void Edit(Build build, bool isDraft = false)
    {
        baseline = build;
        personalSeries = null;
        title.TooltipText = "Имя сборки. Измените его, чтобы создать отдельную серию версий.";
        title.Text = build.Id;
        history.Clear();
        trial = null;
        editor.Hide();
        string id = build.Design.Parts.FirstOrDefault(p => p.Parent == null && p != build.Design.Root)?.Id
            ?? build.Design.Root.Id;
        ShowBuild(build, id, true);
        validBaseline = report.Problem == null;
        view.ShowLayer(null);
        Guide();
        if (!isDraft || !supplied.Builds.Any(b => b.Id == draft.Id)) return;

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

    private sealed record UndoHint(string Action, string Subject, string? Change = null);
    private readonly Stack<(Build Build, string Part, UndoHint Hint)> history = [];

    private void Replace(Build value, string id, UndoHint hint, bool fit = false)
    {
        history.Push((draft, selected, hint));
        ShowBuild(value, id, fit);
    }

    private void UndoBuild()
    {
        if (!Clean() || !history.TryPop(out var last)) return;
        editor.Hide();
        ShowBuild(last.Build, last.Part, true);
        Say("Последнее изменение отменено. Состав, параметры и соединения восстановлены.");
    }

    private void ShowBuild(Build value, string id, bool fit)
    {
        draft = value;
        selected = id;
        dirty = false;
        report = WorkshopAssessment.Inspect(value);
        if (editor.Visible) Properties(page);
        DisplayBuild(value, report, fit);
    }

    private void DisplayBuild(Build value, WorkshopAssessment assessment, bool fit)
    {
        var design = value.Design;
        rows.Clear();
        tree.Clear();
        void Branch(TreeItem root, string? parent)
        {
            foreach (var part in design.Parts.Where(p => p.Parent == parent))
            {
                var row = tree.CreateItem(root);
                rows.Add(part.Id, row);
                row.SetMetadata(0, part.Id);
                string name = WorkshopNames.Part(design, part.Id);
                string mark = part.Cargo ? " · груз" : parent == null && part != design.Root ? " · вне" : "";
                row.SetText(0, name + mark);
                row.SetText(1, Kg(part.Profile.MassKg));
                row.SetTextAlignment(1, HorizontalAlignment.Center);
                row.SetTooltipText(0, $"{name}  ·  {WorkshopNames.Mount(design, part)}  ·  {Kg(part.Profile.MassKg)}");
                Branch(row, part.Id);
            }
        }
        Branch(tree.CreateItem(), null);
        rows[selected].Select(0);
        tree.ScrollToItem(rows[selected]);
        composition.Text = $"СОСТАВ  ·  {rows.Count}";
        total.Text = Kg(assessment.MassKg);
        load.Text = $"{Amount(design.LoadKg)} из {Kg(design.CapacityKg)}";
        capacity.Text = trial == null ? "НА БОРТУ" : "ПРИМЕРКА";
        ShowUndo();
        title.Editable = trial == null;
        view.Present(value, selected, fit, trial != null);
        Overview();
    }

    private void Select(string id)
    {
        if (id == selected) return;
        if (!Clean())
        {
            rows[selected].Select(0);
            return;
        }
        selected = id;
        rows[id].UncollapseTree();
        rows[id].Select(0);
        tree.ScrollToItem(rows[id]);
        view.Present(draft, id);
        editor.Hide();
        Overview();
        Guide();
    }

    private Transform3 LoosePosition(PartProfile profile)
    {
        double y = Design.Parts.Where(x => x.Parent == null).Max(x => x.Local.Y + x.Profile.WidthM / 2);
        return new(0, y + .5 + profile.WidthM / 2, profile.HeightM / 2);
    }

    private Build WithLoosePart(PartProfile profile)
    {
        int number = 1;
        string id;
        // Incomplete drafts can still refer to a missing slot. Don't adopt its settings.
        do id = $"{profile.Kind.ToString().ToLowerInvariant()}{number++}";
        while (rows.ContainsKey(id) || draft.Sensors.Any(s => s?.Part == id) || draft.Payloads.Any(p => p?.Part == id) ||
            draft.RemoteNodes?.Parts.Contains(id) == true || draft.RemoteNodes?.Selected == id);
        var part = new Part(id, profile, null, null, LoosePosition(profile));
        return draft with { Design = Design with { Parts = [.. Design.Parts, part] } };
    }

    private void AddPart(Build next)
    {
        if (!Clean()) return;
        editor.Hide();
        string id = next.Design.Parts[^1].Id;
        Replace(next, id, new("добавление", WorkshopNames.Part(next.Design, id)), true);
        view.ShowLayer(null);
        Say("Модуль размещён рядом. Примерьте его на крепление или задайте точное положение в настройках.");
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
        bool lastCamera = Current.Profile.Functions.Contains(FunctionKind.Camera) && design.Owner(FunctionKind.Camera) == null;
        var sensors = draft.Sensors.Where(s => s == null || (s.Part == null ? !lastCamera : s.Part != selected)).ToArray();
        // A build without cameras still requires a dormant default channel.
        if (lastCamera && sensors.Length == 0) sensors = [new(SensorChannel.Visual)];
        var loads = draft.Payloads.Where(p => p?.Part != selected).ToArray();
        editor.Hide();
        Replace(draft with { Design = design, Sensors = sensors, Payloads = loads }, design.Root.Id,
            new("удаление", PartName(selected)), true);
        Say("Узел, его соединения, каналы и нагрузки удалены из рабочей копии.");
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
        Build candidate;
        try
        {
            candidate = Candidate();
            candidate.Validate();
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        {
            Say($"Версию пока нельзя сохранить. {error.Message}", true, untilEdit: true);
            return;
        }

        string result = SavedVersion && !HasWorkshopChanges ? "Версия в каталоге." : "Версию можно сохранить.";
        result += " Бой проверим в «Подготовке».";
        var notes = WorkshopNotes(report.Problem == null ? report : WorkshopAssessment.Inspect(candidate)).ToArray();
        string more = notes.Length > 1 ? $"  Ещё в подсказке · {notes.Length - 1}" : "";
        Say(notes.Length == 0 ? result : $"{result}\n{notes[0]}{more}", untilEdit: true);
        message.TooltipText = string.Join("\n", notes.Prepend(result).Append(
            "Здесь учтены штатные запасы. Размещение, связь и снабжение проверяются при открытии боя."));
    }

    private IEnumerable<string> WorkshopNotes(WorkshopAssessment state)
    {
        var functions = state.Functions.ToLookup(f => f.Part);
        foreach (var part in Design.Parts.OrderByDescending(p => Design.Installed(p.Id))
                     .ThenByDescending(p => p.Id == selected))
        {
            string name = PartName(part.Id);
            bool installed = Design.Installed(part.Id);
            if (part.Profile.Kind == PartKind.Generator)
            {
                var source = state.Sources.Single(s => s.Id == part.Id);
                if (source.Running) continue;
                bool wire = Design.Connections.Any(c => c.Service == Service.Power && c.From == part.Id);
                if (!installed) name += $" · {Location(Design, part).ToLowerInvariant()}";
                if (source.FuelMl == 0)
                    yield return $"{name} · {(wire ? "провод есть, нет топлива" : "нет провода и топлива")}. «Настроить узел» → «Питание».";
                else if (!wire && installed)
                    yield return $"{name} без провода не подаёт питание. Проверьте соединения на слое «Питание».";
                else yield return $"{name} · {(wire ? "не готов" : "выход не подключён")}.";
            }
            else if (part.Profile.Kind == PartKind.Battery && ChargeLimit(part, draft) == 0 &&
                Design.Connections.Any(c => c.Service == Service.Power && c.To == part.Id))
                yield return $"{name} не принимает заряд (0 Вт). «Настроить узел» → «Питание».";
            else if (installed && !functions.Contains(part.Id) && !state.Supplied.Contains(part.Id) &&
                part.Profile.Ports.Any(p => p.Direction != PortDirection.Out && p.Services.Contains(Service.Power)))
                yield return $"{name} · нет питания. Проверьте вход на слое «Питание».";

            foreach (var function in functions[part.Id])
            {
                if (function.Problem == null) continue;
                string activity = function.Load ?? NameOf(function.Function);
                string subject = name == activity ? name : $"{name} · {activity}";
                yield return $"{subject} · {function.Problem}";
            }
        }
    }

    private bool clearMessageOnEdit;

    private void CopyEdited()
    {
        if (clearMessageOnEdit) Guide();
        RefreshCopy();
    }

    private void Say(string text, bool error = false, bool untilEdit = false)
    {
        clearMessageOnEdit = untilEdit;
        message.AddThemeColorOverride("font_color", error ? Red : Teal);
        message.Text = error ? WorkshopNames.Reason(Design, text) : text;
        message.TooltipText = message.Text;
    }

    private T Place<T>(T control, int x, int y, int w, int h) where T : Control
    {
        control.Position = new(x, y);
        control.Size = new(w, h);
        bench.AddChild(control);
        return control;
    }

    private static StyleBoxFlat Box(Color color)
    {
        var style = new StyleBoxFlat { BgColor = color, ContentMarginLeft = 8, ContentMarginRight = 8 };
        style.SetCornerRadiusAll(5);
        return style;
    }

    internal static void StylePartRows(Control list, StyleBoxFlat selected)
    {
        var hovered = (StyleBoxFlat)selected.Duplicate();
        hovered.BgColor = Mint;
        list.AddThemeStyleboxOverride("hovered", hovered);
        foreach (var state in new[] { "selected", "selected_focus", "hovered_selected", "hovered_selected_focus" })
            list.AddThemeStyleboxOverride(state, selected);
        list.AddThemeColorOverride("font_color", Ink);
        list.AddThemeColorOverride("font_hovered_color", Ink);
        if (list is Tree) list.AddThemeColorOverride("font_hovered_dimmed_color", Ink);
        list.AddThemeColorOverride("font_selected_color", Colors.White);
        list.AddThemeColorOverride("font_hovered_selected_color", Colors.White);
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
        b.AddThemeStyleboxOverride("disabled", Box(new("e5e8e4")));
        b.AddThemeColorOverride("font_disabled_color", Muted);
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
        field.AddThemeColorOverride("font_placeholder_color", Muted);
        field.AddThemeColorOverride("font_selected_color", Ink);
        field.AddThemeColorOverride("caret_color", Teal);
        field.AddThemeColorOverride("selection_color", Mint);
        field.AddThemeColorOverride("clear_button_color", Muted);
        field.AddThemeColorOverride("clear_button_color_pressed", Teal);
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
        choice.AddThemeStyleboxOverride("disabled", Box(new("e5e8e4")));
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
