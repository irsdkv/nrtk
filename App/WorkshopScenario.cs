using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private static readonly string[] Maps = [.. Terrain.MapIds];
    private static readonly (string Id, string Name, string Purpose)[] Presets =
    [
        ("pass", "Упражнение · Атлас", "1 мин · движение и орудие"),
        ("mixed", "Земля и воздух", "Полёт и наблюдение"),
        ("communications", "Связь и обмен", "Радиосеть и помехи"),
        ("command", "Командование", "Передача управления · Красные"),
        ("campaign", "Трое суток", "Дежурства и поставки"),
        ("service", "Снабжение и замена", "Замена камеры")
    ];

    private sealed record Plan(string Name, Scenario Data);
    private const string DraftFile = "scenario-draft-v2", PlansFile = "scenarios-v2";
    private const string PlanCheckMessage = "Проверьте состав и цели сторон. Бой откроется на паузе после проверки сценария.";
    // An edit keeps its source. Only opening another plan records the source to restore.
    private readonly Stack<(Plan Plan, (string? SavedName, int Preset)? Source,
        string? ApprovedActor, (string Side, string? Vehicle)? Focus)> undo = new();
    private (Scenario Context, string Contents, bool Linked)? draftState;
    private Scenario scenario = null!;
    private LineEdit planName = null!;
    private Control planNameVoiceStatus = null!;
    private RichTextLabel status = null!;
    private Control planEditor = null!, filing = null!;
    private ColorRect planOverview = null!;
    private VBoxContainer form = null!, menu = null!;
    private ScrollContainer body = null!;
    private Button back = null!, openPlan = null!, editorLaunch = null!;
    private Label editorRole = null!;
    private OptionButton plans = null!;
    private Plan[] savedPlans = [];
    private (string? SavedName, int Preset) currentSource = (null, -1);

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
        filing = new() { Position = new(341, 88), Size = new(638, 36) };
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

        Put(A.Text("Подготовка", 21, A.White, true), 24, 0, 140, 64);
        Put(new ColorRect { Color = new("59706a") }, 168, 20, 1, 24);
        editorRole = Put(A.Text("", 16, A.White), 192, 0, 730, 64);
        editorRole.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        editorLaunch = Put(Act("Открыть бой на паузе", StartPlan), 942, 12, 194, 40);
        editorLaunch.Name = "EditorLaunchPlan";
        A.Paint(editorLaunch, A.White, A.Ink);
        editorLaunch.AddThemeFontOverride("font", A.Bold);
        editorLaunch.AddThemeFontSizeOverride("font_size", 15);
        editorLaunch.AddThemeColorOverride("font_disabled_color", A.Muted);

        Put(new ColorRect { Color = A.Paper }, 0, 64, 1160, 696);
        Put(A.Heading("Все настройки"), 24, 71, 307, 44);
        Put(A.Text("СЦЕНАРИИ", 14, A.Muted, true), 24, 121, 248, 23);
        Put(A.Text("Имя для сохранения", 14, A.Muted), 342, 64, 245, 24);
        planName = AtlasUi.Place(filing, Field(""), 0, 0, 245, 36);
        planName.Name = "ScenarioName";
        planName.PlaceholderText = "Имя сценария";
        planName.AccessibilityName = "Имя сценария";
        planName.MouseEntered += () => planName.TooltipText = $"Имя для сохранения · {planName.Text}";
        Button FileAction(string label, Action action, int left, int width, string hint)
        {
            var button = A.Place(filing, Act(label, action), left, 0, width, 36);
            button.AddThemeFontOverride("font", A.Bold);
            button.AddThemeFontSizeOverride("font_size", 15);
            button.TooltipText = hint;
            return button;
        }
        var savePlan = FileAction("Сохранить", () => SavePlan(false), 258, 116, "Сохранить сценарий под указанным именем");
        var copyPlan = FileAction("Копия", () => SavePlan(true), 383, 85, "Сохранить отдельный сценарий с новым именем");
        back = FileAction("Отменить правку", Undo, 477, 161, "Вернуть предыдущие настройки или сценарий");
        var overview = Put(Act("← Обзор", ShowPlanOverview), 1004, 88, 134, 36);
        overview.TooltipText = "К обзору сценария · Esc";
        overview.AddThemeFontOverride("font", A.Bold);
        overview.AddThemeFontSizeOverride("font_size", 15);

        Put(new ColorRect { Color = A.Rule }, 286, 151, 1, 523);
        Put(new ColorRect { Color = A.Rule }, 24, 688, 1112, 1);
        status = AtlasUi.Place(setup, new RichTextLabel { Name = "PlanStatus", SelectionEnabled = true },
            22, 702, 798, 52);
        status.AddThemeFontOverride("normal_font", AtlasUi.Bold);
        status.AddThemeFontSizeOverride("normal_font_size", 15);
        planNameVoiceStatus = AtlasUi.Place(setup, new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore }, 22, 702, 798, 28);
        planNameVoice = AtlasUi.Place(filing, new FieldVoiceRow(planNameVoiceStatus)
        {
            StatusVisible = visible => { if (GodotObject.IsInstanceValid(status)) status.Visible = !visible; }
        }, 173, 0, 72, 36);
        planNameVoice.Register(planName, "Имя сценария", () =>
        {
            var captured = scenario;
            return (() => ReferenceEquals(captured, scenario), "Имя для сохранения сценария");
        });

        plans = Put(Choice([]), 24, 151, 248, 36);
        plans.Name = "PresetChoice";
        plans.AccessibilityName = "Готовые и сохранённые сценарии";
        plans.MouseEntered += () => plans.TooltipText = plans.Text;
        openPlan = Put(Act("Открыть", OpenPlan), 24, 192, 87, 35);
        openPlan.TooltipText = "Открыть выбранный сценарий. «Отменить правку» вернёт текущий.";
        plans.ItemSelected += _ => openPlan.Disabled = false;
        var restore = Put(Act("Вернуть черновик", RestorePlan), 117, 192, 155, 35);
        restore.TooltipText = "Открыть последнее автосохранение, если оно есть.";
        A.Paint(restore, AtlasAction.Link);
        menu = Put(new VBoxContainer(), 24, 237, 248, 441);
        menu.AddThemeConstantOverride("separation", 2);
        body = Put(new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true
        }, 302, 151, 834, 524);
        form = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        form.AddThemeConstantOverride("separation", 10);
        body.AddChild(form);
        planNumberVoice = Put(new FieldVoiceRow { Name = "PlanNumericVoice", ReviewActive = active => submit.Disabled = active, RevealField = field => body.EnsureControlVisible(field) }, 302, 151, 834, 56);
        void LayoutNumericVoice()
        {
            float height = planNumberVoice.Visible ? Math.Max(56, planNumberVoice.GetCombinedMinimumSize().Y) : 0;
            planNumberVoice.Size = new(834, height);
            float inset = height > 0 ? height + 8 : 0;
            body.Position = new(302, 151 + inset);
            body.Size = new(834, 524 - inset);
        }
        planNumberVoice.VisibilityChanged += LayoutNumericVoice;
        planNumberVoice.MinimumSizeChanged += LayoutNumericVoice;

        submit = Put(Act("Применить", () => { if (!planNumberVoice.Busy) readPlan!(); }, edit: true), 842, 706, 144, 38);
        reset = Put(Act("Сбросить поля", () => { RefreshPlan(); Alert("Правки полей сброшены."); }, null, true),
            996, 706, 142, 38);
        submit.AddThemeFontSizeOverride("font_size", 16);
        submit.AddThemeFontOverride("font", A.Bold);
        A.Paint(submit, AtlasAction.Primary);
        A.Paint(reset, AtlasAction.Link);
        void FilingAdmission() => savePlan.Disabled = copyPlan.Disabled = planNameVoice.Busy || planNumberVoice.Busy;
        planNameVoice.ActivityChanged += FilingAdmission;
        planNumberVoice.ActivityChanged += FilingAdmission;
        planNumberVoice.ActivityChanged += RefreshEditorBudget;
        savePlan.TreeExiting += () =>
        {
            planNameVoice.ActivityChanged -= FilingAdmission;
            planNumberVoice.ActivityChanged -= FilingAdmission;
            planNumberVoice.ActivityChanged -= RefreshEditorBudget;
        };

        string? fileError = null;
        try { savedPlans = ReadPlans(); }
        catch (Exception e) { fileError = LocalFile.Explain(e); }
        ListPlans(0);
        LoadPreset(0, firstMap, firstSide, initial: true);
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
        openPlan.Disabled = false;
    }

    private void LoadPreset(int index, string? map, string? player, bool initial = false)
    {
        var (id, name, _) = Presets[index];
        var preset = Battle.ReadPreset(id);
        if (id == "campaign" && campaignRename != null) preset = campaignRename.Apply(preset);
        LoadPlan(new(name, preset with { Map = map ?? preset.Map, PlayerSide = player }), index, initial);
    }

    private void OpenPlan()
    {
        int index = plans.Selected;
        if (index < 0) throw new InvalidDataException("Выберите сценарий в списке.");
        if (index < Presets.Length) LoadPreset(index, scenario.Map, scenario.PlayerSide);
        else LoadPlan(savedPlans[index - Presets.Length]);
    }

    private static string? ReadDraft() => LocalFile.Read(DraftFile) ?? LocalFile.Read("scenario-draft-v1");

    private void RestorePlan()
    {
        var json = ReadDraft() ?? throw new InvalidDataException("Автосохранения пока нет.");
        LoadPlan(Scenario.Read<Plan>(json));
        draftState = (scenario, json, true);
    }

    private static Scenario PlanData(Plan plan)
    {
        if (!Maps.Contains(plan.Data.Map) || plan.Data.Format != 1 || plan.Data.Goals.Length != 2)
            throw new InvalidDataException("Проверьте формат сценария, карту и цели сторон.");
        var data = plan.Data.ExplicitControl() with
        {
            Vehicles = plan.Data.Vehicles.Select(v => v with { Side = plan.Data.SideOf(v.Vehicle) }).ToArray()
        };
        Organization.Validate(data);
        return data;
    }

    private void LoadPlan(Plan plan, int presetIndex = -1, bool initial = false)
    {
        var data = PlanData(plan);
        if (!initial) undo.Push((new(planName.Text, scenario), currentSource, null, (Side, placementId)));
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
        currentSource = (savedIndex < 0 ? null : plan.Name, presetIndex);
        SelectPlanSource(savedIndex);
        RefreshPlan();
        Alert(PlanCheckMessage);
    }

    private void SelectPlanSource(int savedIndex)
    {
        int index = savedIndex < 0 ? currentSource.Preset : Presets.Length + savedIndex;
        plans.Select(index);
        openPlan.Disabled = index < 0;
        if (index < 0) plans.Text = "Выберите сценарий…";
    }

    private void SavePlan(bool copy)
    {
        if (planNameVoice.Busy || planNumberVoice.Busy) return;
        var name = planName.Text.Trim();
        if (name.Length == 0) throw new InvalidDataException("Укажите имя сценария.");
        var existing = ReadPlans();
        if (copy)
        {
            var root = $"{name} · копия";
            name = root;
            for (int n = 2; existing.Any(p => p.Name == name); n++) name = $"{root} {n}";
        }
        if (name != currentSource.SavedName && existing.Any(p => p.Name == name))
            throw new InvalidDataException("Имя уже занято. Выберите другое имя или сохраните копию.");
        Plan[] next = [.. existing.Where(p => p.Name != name), new(name, scenario)];
        LocalFile.Write(PlansFile, Scenario.Write(next), json => Scenario.Read<Plan[]>(json));
        savedPlans = next;
        planName.Text = name;
        currentSource = (name, -1);
        ListPlans(Presets.Length + next.Length - 1);
        if (planOverview.Visible) DrawOverview();
        Alert($"Сохранён сценарий «{name}». Совместимость проверяется при открытии боя.");
    }

    private void UpdatePlan(Scenario next, string? approvedActor = null, Placement? focus = null, string? draftMessage = null)
    {
        var previous = new Plan(planName.Text, scenario);
        undo.Push((previous, null, approvedActor, focus == null ? null : (Side, placementId)));
        scenario = next;
        if (focus != null)
        {
            planEditor.Hide();
            showActors = false;
            SelectSide(focus.Side!, focus.Vehicle);
        }
        RecordPlan(previous, draftMessage);
    }

    private void Undo()
    {
        var (previous, source, approvedActor, focus) = undo.Pop();
        var outgoing = source == null ? new Plan(planName.Text, scenario) : null;
        // Different files can advertise identical program metadata.
        if (approvedActor != null) trusted.Remove(approvedActor);
        if (focus == null) RestoreRestSelection(previous.Data);
        scenario = previous.Data;
        if (source is { } previousSource)
        {
            currentSource = previousSource;
            planName.Text = previous.Name;
            SelectPlanSource(Array.FindIndex(savedPlans, p => p.Name == currentSource.SavedName));
        }
        if (focus is { } previousFocus)
        {
            SelectSide(previousFocus.Side, previousFocus.Vehicle);
            showActors = false;
        }
        RecordPlan(outgoing);
    }

    private void RecordPlan(Plan? outgoing, string? draftMessage = null)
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
        if (outgoing == null)
        {
            Alert("Вернули предыдущий план. Черновик не изменился.");
            return;
        }

        try
        {
            var plan = new Plan(planName.Text.Trim(), scenario);
            string next = Scenario.Write(plan);
            var stored = ReadDraft();
            // Loading can normalize a draft. Keep its source text, or a declined
            // replacement, only while editing the same plan against the same file.
            bool? linked = draftState is { } last && ReferenceEquals(last.Context, outgoing.Data)
                && stored == last.Contents ? last.Linked : null;
            if (stored == null || linked == true || linked == null &&
                (stored == next || stored == Scenario.Write(outgoing with { Name = outgoing.Name.Trim() })))
            {
                WriteDraft(next, stored, draftMessage);
                return;
            }

            draftState = (scenario, stored, false);
            Alert("Черновик не заменён. Правки только в подготовке. Чтобы записать план отдельно, нажмите «Сохранить» или «Копия».", true);
            if (linked == false) return;
            string question;
            try
            {
                var other = Scenario.Read<Plan>(stored);
                PlanData(other);
                question = string.IsNullOrWhiteSpace(other.Name) ? "Заменить черновик без имени?" :
                    $"Заменить другой черновик «{other.Name}»?";
            }
            catch (Exception) { question = "Черновик не открывается. Заменить его?"; }
            ConfirmCopy("ПОДГОТОВКА", question,
                "Правка уже применена. Замена сотрёт прежний черновик. «Отмена» оставит его на месте. Чтобы записать план отдельно, нажмите «Сохранить» или «Копия».",
                "Заменить черновик", () =>
                {
                    if (!ReferenceEquals(scenario, plan.Data) || pendingFields || planName.Text.Trim() != plan.Name)
                    {
                        Alert("План изменился. Черновик не заменён. Проверьте текущие настройки.", true);
                        return;
                    }
                    draftState = null;
                    WriteDraft(next, stored, draftMessage);
                });
        }
        catch (Exception e) { DraftError(e); }
    }

    private void WriteDraft(string next, string? stored, string? draftMessage)
    {
        try
        {
            if (stored != next)
                LocalFile.Write(DraftFile, next, json =>
                {
                    Scenario.Read<Plan>(json);
                    if (ReadDraft() != stored)
                        throw new InvalidDataException("Черновик изменился. Проверьте его перед заменой.");
                });
            draftState = (scenario, next, true);
            Alert(draftMessage ?? "Черновик сохранён автоматически. «Сохранить» запишет сценарий под указанным именем.");
        }
        catch (Exception e) { DraftError(e); }
    }

    private void DraftError(Exception error) =>
        Alert($"Не удалось записать черновик. {LocalFile.Explain(error)} Для отдельного сценария нажмите «Копия».", true);

    private void RefreshPlan()
    {
        back.Disabled = undo.Count == 0;
        Empty(menu);
        Empty(form);
        planNumberVoice.Reset();
        body.ScrollVertical = 0;
        pendingFields = false;
        readPlan = null;
        submit.Visible = reset.Visible = false;
        planOverview.Visible = !planEditor.Visible;
        status.Size = new(!planEditor.Visible && scenario.Budget != null ? 598 : 798, 52);
        planNameVoiceStatus.Size = new(status.Size.X, 28);
        editorRole.Text = $"Ваша роль в бою   ·   {(scenario.PlayerSide == null ? "Исследователь" : TeamPresentation.Name(scenario.PlayerSide))}" +
            (sessionReturn != null ? "       /       Изменения относятся к новому бою" : "");
        planName.AddThemeFontOverride("font", planEditor.Visible ? A.Body : A.Display);
        planName.AddThemeFontSizeOverride("font_size", planEditor.Visible ? 15 : 30);
        planName.Position = planEditor.Visible ? Vector2.Zero : new(-317, -4);
        planName.Size = planEditor.Visible ? new(165, 36) : new(482, 44);
        if (planEditor.Visible) ShowSection();
        else DrawOverview();
        RefreshEditorBudget();
    }

    private void VersionList()
    {
        var map = Labeled("Карта", Choice(Maps.Select(id => new Terrain(id).Name)));
        map.Name = "MapChoice";
        map.Select(Array.IndexOf(Maps, scenario.Map));
        map.ItemSelected += i => UpdatePlan(scenario with { Map = Maps[i] });
        var sides = scenario.Goals.Select(g => g.Side).ToArray();
        var player = Labeled("Ваша роль в бою", Choice(["Исследователь", .. sides.Select(s => $"Игра · {TeamPresentation.Name(s)}")]));
        player.Name = "PlayerSide";
        player.Select(Array.IndexOf(sides, scenario.PlayerSide) + 1);
        player.ItemSelected += i => UpdatePlan(scenario with { PlayerSide = i == 0 ? null : sides[i - 1] });
        var mode = Labeled("Режим", Choice(["Интерактивная игра", "Сравнение"]));
        mode.Name = "DecisionMode";
        mode.Select((int)scenario.Mode);
        mode.ItemSelected += i => UpdatePlan(scenario with { Mode = (DecisionMode)i });
        Note("Карта, роль и режим меняются сразу. Слева выберите, какую сторону настроить. Это не меняет вашу роль в бою.");
        Note((scenario.PlayerSide == null ? "Исследователю видны обе стороны." : "В бою вы даёте указания участникам своей стороны.") +
            " В режиме сравнения опоздание программы ставит бой на техническую паузу.");
        var row = Row();
        var caption = Text("СТОРОНА  /  МАШИНА", 14, Muted, true);
        caption.CustomMinimumSize = new(394, 22);
        row.AddChild(caption);
        row.AddChild(Text("СБОРКА  /  ВЕРСИЯ", 14, Muted, true));
        row.AddChild(Act("Каталог техники", () => Go(AtlasPage.Catalog)));
        int number = 0;
        foreach (var v in scenario.Vehicles)
        {
            row = Row();
            var label = Text($"{TeamPresentation.For(v.Side).Name}  /  {v.Vehicle}", 16, SideColor(v.Side), true);
            label.CustomMinimumSize = new(394, 35);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            row.AddChild(label);
            var pick = BuildPicker($"Version{number++}", v);
            pick.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(pick);
        }
    }

    private Episode CreateBattle(bool terra)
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
        var plan = terra ? TerraGame.Prepare(scenario with { Mode = terraMode }, catalog, terraProvider, terraModel) : scenario with { Actors = actors };
        return Episode.Load(Scenario.Write(catalog), Scenario.Write(plan), cutReturnUs);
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
