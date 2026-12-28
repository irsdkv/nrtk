using Godot;

namespace Nrtk;

public partial class Workshop
{
    private static readonly string[] Maps = [.. Terrain.MapIds];
    private static readonly (string Id, string Name, string Purpose)[] Presets =
    [
        ("pass", "Наземный бой", "Движение и нагрузка"),
        ("mixed", "Земля и воздух", "Полёт и наблюдение"),
        ("communications", "Связь и обмен", "Радиосеть и помехи"),
        ("command", "Командование", "Передача управления · Север"),
        ("campaign", "Трое суток", "Дежурства и поставки"),
        ("service", "Снабжение и замена", "Замена камеры")
    ];

    private sealed record Plan(string Name, Scenario Data);
    private const string DraftFile = "scenario-draft-v2", PlansFile = "scenarios-v2";
    private readonly Stack<(Plan Plan, string? Source, string? ApprovedActor, (string Side, string? Vehicle)? Focus)> undo = new();
    private Scenario scenario = null!;
    private LineEdit planName = null!;
    private RichTextLabel status = null!;
    private Control planEditor = null!, filing = null!;
    private ColorRect planOverview = null!;
    private VBoxContainer form = null!, menu = null!;
    private ScrollContainer body = null!;
    private Button back = null!;
    private OptionButton plans = null!;
    private Plan[] savedPlans = [];
    private string? currentName;

    private void Prepare()
    {
        if (scenario != null)
        {
            // Rebuild file pickers after leaving the editor cleared the launch approvals.
            int offset = body.ScrollVertical;
            RefreshPlan();
            body.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, offset);
            return;
        }

        planEditor = new() { Name = "PlanEditor", Size = new(1160, 760), Visible = false };
        planOverview = new() { Name = "Overview", Size = new(1160, 760), Color = AtlasUi.Paper };
        filing = new() { Size = new(638, 36) };
        setup.AddChild(planEditor);
        setup.AddChild(planOverview);
        setup.AddChild(filing);
        T Put<T>(T c, int x, int y, int width, int height) where T : Control
        {
            planEditor.AddChild(c);
            c.Position = new(x, y);
            c.Size = new(width, height);
            return c;
        }

        Put(Text("Новый бой", 22, Colors.White, true), 22, 14, 152, 44);
        planName = AtlasUi.Place(filing, Field(""), 0, 0, 245, 36);
        planName.Name = "ScenarioName";
        planName.PlaceholderText = "Имя сценария";
        planName.TooltipText = "Имя для сохранения сценария";
        AtlasUi.Place(filing, Act("Сохранить", () => SavePlan(false)), 258, 0, 116, 36);
        AtlasUi.Place(filing, Act("Копия", () => SavePlan(true)), 383, 0, 85, 36);
        back = AtlasUi.Place(filing, Act("Отменить правку", Undo), 477, 0, 161, 36);
        Put(Act("← Обзор", ShowPlanOverview), 827, 19, 99, 36);
        Put(Act("Открыть на паузе", StartPlan, Mint), 942, 19, 196, 36);

        Put(new ColorRect { Color = Paper }, 0, 74, 1160, 686);
        Put(new ColorRect { Color = Pale }, 0, 690, 1160, 70);
        status = AtlasUi.Place(setup, new RichTextLabel { Name = "PlanStatus", SelectionEnabled = true },
            22, 702, 798, 52);
        status.AddThemeFontOverride("normal_font", AtlasUi.Bold);
        status.AddThemeFontSizeOverride("normal_font_size", 15);
        submit = Put(Act("Применить", () => readPlan!(), Teal, true), 842, 706, 144, 38);
        reset = Put(Act("Сбросить поля", () => { RefreshPlan(); Alert("Правки полей сброшены."); }, null, true),
            996, 706, 142, 38);
        Put(Text("СЦЕНАРИИ", 14, Muted, true), 22, 94, 242, 22);
        plans = Put(Choice([]), 22, 125, 242, 36);
        plans.Name = "PresetChoice";
        plans.MouseEntered += () => plans.TooltipText = plans.Text;
        Put(Act("Открыть выбранный", OpenPlan), 22, 169, 242, 36);
        Put(Act("Вернуть автосохранение", RestorePlan), 22, 214, 242, 36);
        menu = Put(new VBoxContainer(), 22, 267, 242, 408);
        menu.AddThemeConstantOverride("separation", 4);
        body = Put(new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true
        }, 296, 94, 842, 580);
        form = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        form.AddThemeConstantOverride("separation", 10);
        body.AddChild(form);

        string? fileError = null;
        try { savedPlans = ReadPlans(); }
        catch (Exception e) { fileError = LocalFile.Explain(e); }
        ListPlans(0);
        LoadPlan(Preset(0, firstMap, firstSide), initial: true);
        if (fileError != null) Alert(fileError, true);
    }

    private static Plan[] ReadPlans()
    {
        var library = Scenario.Read<Plan[]>(LocalFile.Read(PlansFile) ?? LocalFile.Read("scenarios-v1") ?? "[]");
        if (library.Any(p => p == null)) throw new InvalidDataException("Проверьте список сохранённых сценариев.");
        return library;
    }

    private void ListPlans(int index)
    {
        plans.Clear();
        foreach (var p in Presets) plans.AddItem(p.Name);
        for (int i = 0; i < savedPlans.Length; i++) plans.AddItem($"{i + 1} · {savedPlans[i].Name}");
        plans.Select(index);
    }

    private Plan Preset(int index, string? map, string? player)
    {
        var (id, name, _) = Presets[index];
        var preset = Battle.ReadPreset(id);
        if (id == "campaign" && campaignRename != null) preset = campaignRename.Apply(preset);
        return new(name, preset with { Map = map ?? preset.Map, PlayerSide = player });
    }

    private void OpenPlan()
    {
        int index = plans.Selected;
        if (index < 0) throw new InvalidDataException("Выберите сценарий в списке.");
        LoadPlan(index < Presets.Length ? Preset(index, scenario.Map, scenario.PlayerSide) : savedPlans[index - Presets.Length]);
    }

    private void RestorePlan()
    {
        var json = LocalFile.Read(DraftFile) ?? LocalFile.Read("scenario-draft-v1") ??
            throw new InvalidDataException("Автосохранения пока нет.");
        LoadPlan(Scenario.Read<Plan>(json));
    }

    private void LoadPlan(Plan plan, bool initial = false)
    {
        if (!Maps.Contains(plan.Data.Map) || plan.Data.Format != 1 || plan.Data.Goals.Length != 2)
            throw new InvalidDataException("Проверьте формат сценария, карту и цели сторон.");
        var data = plan.Data.ExplicitControl() with
        {
            Vehicles = plan.Data.Vehicles.Select(v => v with { Side = plan.Data.SideOf(v.Vehicle) }).ToArray()
        };
        Organization.Validate(data);
        if (!initial) undo.Push((new(planName.Text, scenario), currentName, null, (Side, placementId)));
        trusted.Clear();
        scenario = data;
        tab = worldTab = 0;
        assignmentChoice = null;
        weatherAt = null;
        side = Math.Max(0, Array.FindIndex(data.Goals, g => g.Side == data.PlayerSide));
        person = placementId = conditionPart = null;
        showActors = false;
        planEditor.Hide();
        planName.Text = plan.Name;
        int savedIndex = Array.IndexOf(savedPlans, plan);
        currentName = savedIndex < 0 ? null : plan.Name;
        plans.Select(savedIndex < 0 ? Array.FindIndex(Presets, p => p.Name == plan.Name) : Presets.Length + savedIndex);
        RefreshPlan();
        Alert("После правки черновик обновится автоматически. При открытии боя проверим совместимость техники и программ.");
    }

    private void SavePlan(bool copy)
    {
        var name = planName.Text.Trim();
        if (name.Length == 0) throw new InvalidDataException("Укажите имя сценария.");
        var existing = ReadPlans();
        if (copy)
        {
            var root = $"{name} · копия";
            name = root;
            for (int n = 2; existing.Any(p => p.Name == name); n++) name = $"{root} {n}";
        }
        if (name != currentName && existing.Any(p => p.Name == name))
            throw new InvalidDataException("Имя уже занято. Выберите другое имя или сохраните копию.");
        Plan[] next = [.. existing.Where(p => p.Name != name), new(name, scenario)];
        LocalFile.Write(PlansFile, Scenario.Write(next), json => Scenario.Read<Plan[]>(json));
        savedPlans = next;
        planName.Text = currentName = name;
        ListPlans(Presets.Length + next.Length - 1);
        if (planOverview.Visible) DrawOverview();
        Alert($"Сохранён сценарий «{name}». Совместимость проверяется при открытии боя.");
    }

    private void UpdatePlan(Scenario next, string? approvedActor = null, Placement? focus = null, string? draftMessage = null)
    {
        undo.Push((new(planName.Text, scenario), currentName, approvedActor, focus == null ? null : (Side, placementId)));
        scenario = next;
        if (focus != null)
        {
            planEditor.Hide();
            showActors = false;
            SelectSide(focus.Side!, focus.Vehicle);
        }
        RecordPlan(draftMessage);
    }

    private void Undo()
    {
        var (previous, source, approvedActor, focus) = undo.Pop();
        // Different files can advertise identical program metadata.
        if (approvedActor != null) trusted.Remove(approvedActor);
        currentName = source;
        if (focus == null) RestoreRestSelection(previous.Data);
        scenario = previous.Data;
        planName.Text = previous.Name;
        if (focus is { } previousFocus)
        {
            SelectSide(previousFocus.Side, previousFocus.Vehicle);
            showActors = false;
        }
        RecordPlan();
    }

    private void RecordPlan(string? draftMessage = null)
    {
        int offset = body.ScrollVertical;
        foreach (var id in trusted.Keys.ToArray())
        {
            var actor = scenario.Actors.FirstOrDefault(a => a.Actor == id);
            if (actor == null || actor.Role != trusted[id].Role || actor.Program != trusted[id].Program)
                trusted.Remove(id);
        }
        RefreshPlan();
        body.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, offset);
        var plan = new Plan(planName.Text.Trim(), scenario);
        try
        {
            LocalFile.Write(DraftFile, Scenario.Write(plan), json => Scenario.Read<Plan>(json));
            Alert(draftMessage ?? "Черновик сохранён автоматически. «Сохранить» запишет сценарий под указанным именем.");
        }
        catch (Exception e) { Alert($"Не удалось записать черновик. {LocalFile.Explain(e)}", true); }
    }

    private void RefreshPlan()
    {
        back.Disabled = undo.Count == 0;
        Empty(menu);
        Empty(form);
        body.ScrollVertical = 0;
        pendingFields = false;
        readPlan = null;
        submit.Visible = reset.Visible = false;
        planOverview.Visible = !planEditor.Visible;
        filing.Position = planEditor.Visible ? new(180, 19) : new(341, 88);
        if (planEditor.Visible) ShowSection();
        else DrawOverview();
    }

    private void VersionList()
    {
        var row = Row();
        var map = Choice(Maps.Select(id => new Terrain(id).Name));
        map.Name = "MapChoice";
        map.Select(Array.IndexOf(Maps, scenario.Map));
        map.ItemSelected += i => UpdatePlan(scenario with { Map = Maps[i] });
        var sides = scenario.Goals.Select(g => g.Side).ToArray();
        var player = Choice(["Исследователь", .. sides.Select(s => $"Игра за «{s}»")]);
        player.Name = "PlayerSide";
        player.Select(Array.IndexOf(sides, scenario.PlayerSide) + 1);
        player.ItemSelected += i => UpdatePlan(scenario with { PlayerSide = i == 0 ? null : sides[i - 1] });
        var mode = Choice(["Интерактивная игра", "Сравнение"]);
        mode.Name = "DecisionMode";
        mode.Select((int)scenario.Mode);
        mode.ItemSelected += i => UpdatePlan(scenario with { Mode = (DecisionMode)i });
        foreach (var control in new[] { map, player, mode })
        {
            control.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(control);
        }
        Note("У игрока доступны акторы выбранной стороны. В сравнении опоздание программы ставит бой на техническую паузу.");
        row = Row();
        var caption = Text("СТОРОНА  /  МАШИНА", 14, Muted, true);
        caption.CustomMinimumSize = new(394, 22);
        row.AddChild(caption);
        row.AddChild(Text("СБОРКА  /  ВЕРСИЯ", 14, Muted, true));
        row.AddChild(Act("Каталог техники", () => Go(AtlasPage.Catalog)));
        int number = 0;
        foreach (var v in scenario.Vehicles)
        {
            row = Row();
            var label = Text($"{v.Side}  /  {v.Vehicle}", 16, Teal, true);
            label.CustomMinimumSize = new(394, 35);
            label.ClipText = true;
            label.TooltipText = label.Text;
            row.AddChild(label);
            var pick = BuildPicker($"Version{number++}", v);
            pick.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(pick);
        }
    }

    private Episode CreateBattle()
    {
        var catalog = new Catalog(supplied.Format, ReadyBuilds).ForScenario(scenario);
        var sources = catalog.SpareSources();
        foreach (var item in scenario.Stock)
            if (item.Kind == StockKind.Module && item.Spare is { EnergyUj: > 0 } spare && !sources.ContainsKey(spare.Model))
                throw new InvalidDataException($"«{item.Id}» · нет сборки для модуля с энергией. Верните версию сборки или замените модуль в «Склад и резерв».");
        var actors = scenario.Actors.Select(a => a with
        {
            OpponentFileSha256 = scenario.PlayerSide != null && a.Side != scenario.PlayerSide &&
                trusted.TryGetValue(a.Actor, out var file) ? file.FileSha256 : null
        }).ToArray();
        return Episode.Load(Scenario.Write(catalog), Scenario.Write(scenario with { Actors = actors }), cutReturnUs);
    }

    private void Alert(string text, bool error = false)
    {
        status.AddThemeColorOverride("default_color", error ? AtlasUi.Rust : AtlasUi.Teal);
        status.Text = status.TooltipText = text;
        status.ScrollToLine(0);
    }

    private Button Act(string text, Action action, Color? color = null, bool edit = false) => Button(text, () =>
    {
        if (!edit && !FieldsReady()) return;
        try { action(); }
        catch (Exception e) { Alert(LocalFile.Explain(e), true); }
    }, color);

    private static void Empty(Control parent)
    {
        foreach (var child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    private HBoxContainer Row()
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        form.AddChild(row);
        return row;
    }

    private void Note(string text)
    {
        var note = Text(text, 15, Muted);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        form.AddChild(note);
    }
}
