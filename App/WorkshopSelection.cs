using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private sealed record Selection(Scenario Plan, Placement? Vehicle, string Caption, string ButtonName,
        Action<Build>? Stage, FieldDomain? Preferred);

    private Selection? selection;
    private string? TargetCaption => selection?.Caption;

    private Build? PinnedBuild(Placement v) => supplied.Builds.Concat(versions.Builds)
        .FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version);

    private string? ModelName(Build? build)
    {
        if (build?.Origin is not { } origin) return null;
        string name = origin.Variant == null ? origin.Original : $"{origin.Original} · {origin.Variant}";
        return supplied.Builds.Any(b => ReferenceEquals(b, build)) ? name : $"на основе {name}";
    }

    private string AssignmentCaption(Build build) =>
        ModelName(build) is { } model ? $"{model} · {Caption(build)}" : Caption(build);

    private Button BuildPicker(string id, Placement? current, LineEdit? name = null, Action<Build>? stage = null,
        bool overview = false)
    {
        var pinned = current == null ? null : PinnedBuild(current);
        if (overview)
        {
            var catalog = Act("Выбрать сборку в каталоге  →", () => Open(null));
            catalog.Name = id;
            catalog.AccessibilityName = catalog.TooltipText = $"Выбрать сборку для «{current!.Vehicle}»\n" +
                (pinned == null ? $"Не найдена · {current.BuildId} · в. {current.Version}" : AssignmentCaption(pinned));
            A.Paint(catalog, AtlasAction.Secondary);
            return catalog;
        }
        var lines = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center };
        lines.AddThemeConstantOverride("separation", 0);
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        lines.AddChild(row);
        var titleLabel = A.Text("", 14, Ink, true);
        titleLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(titleLabel);
        var suffix = A.Text("", 14, Ink, true);
        row.AddChild(suffix);
        var origin = A.Text("", 14, Ink);
        lines.AddChild(origin);
        foreach (var label in new[] { titleLabel, origin })
        {
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            label.ClipText = true;
            label.MaxLinesVisible = 1;
        }
        var button = Act("", () => Open(current == null ? Stage : null), edit: current == null);
        button.Name = id;
        button.CustomMinimumSize = new(0, 37);
        button.AddChild(lines);
        lines.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        lines.OffsetLeft = 10;
        lines.OffsetRight = -10;
        ShowVersion();
        return button;

        void ShowVersion()
        {
            titleLabel.Text = pinned?.Id ?? (current == null ? "Выбрать сборку" : $"Не найдена · {current.BuildId}");
            origin.Text = ModelName(pinned) ?? "";
            origin.Visible = origin.Text.Length > 0;
            int? version = pinned?.Version ?? current?.Version;
            suffix.Text = (version == null ? "" : $"в. {version}   ") + "→  Каталог";
            var choice = lines.GetParent<Button>();
            choice.AccessibilityName = choice.TooltipText = $"{titleLabel.Text}  ·  {suffix.Text}" +
                (origin.Visible ? "\n" + origin.Text : "");
        }

        void Open(Action<Build>? stageBuild)
        {
            string vehicle = current?.Vehicle ?? name!.Text.Trim();
            string caption = $"{TeamPresentation.Name(current == null ? Side : scenario.SideOf(current.Vehicle))} · {(vehicle.Length == 0 ? "Новый экземпляр" : vehicle)}";
            FieldDomain? preferred = current == null || pinned == null ? null : pinned.Flight != null ? FieldDomain.Air :
                pinned.Design.Owner(FunctionKind.Drive) != null ? FieldDomain.Ground : FieldDomain.Device;
            selection = new(scenario, current, caption, id, stageBuild, preferred);
            catalogFocus = pinned;
            Go(AtlasPage.Catalog);
        }

        void Stage(Build build)
        {
            pinned = build;
            stage!(build);
            ShowVersion();
            MarkFields();
        }
    }

    private CatalogTarget? SelectionTarget()
    {
        if (selection is not { } request) return null;
        var current = request.Vehicle;
        return new(request.Caption, b => Inspect(request, b), b => Assign(request, b), request.Preferred,
            current, current == null ? null : PinnedBuild(current), current == null ? null : InitialDuties(current).Summary,
            (build, next) => AssignmentPrices(current, build, next));
    }

    private PlacementAssessment Inspect(Selection request, Build build)
    {
        if (!ReferenceEquals(selection, request) || !ReferenceEquals(scenario, request.Plan))
            return new(null, "Сценарий изменился. Выберите машину заново.", []);
        if (request.Vehicle != null) return PlacementAssessment.Inspect(scenario, request.Vehicle, build, ReadyBuilds);
        return ReadyBuilds.Any(b => ReferenceEquals(b, build)) ? new(scenario, null, []) :
            new(null, "Нужна сохранённая версия сборки.", []);
    }

    private const string LocalPreview = "Оценка техники на старте не гарантирует управление, связь с оператором или победу.";
    private const string PayloadHelp = "Если нужна нагрузка, выберите машину и функцию «Нагрузка». В поле «Управляет в начале» выберите участника, " +
        "разрешите ему «Допуск к назначению» и нажмите «Применить».";

    private string? PayloadNotice(Placement vehicle, Build build)
    {
        if (InReserve(vehicle) || !scenario.Functions.Any(f => f.Vehicle == vehicle.Vehicle &&
            f.Function == FunctionKind.Payload && f.Actor == null)) return null;
        bool loaded = build.PayloadOptions().Any(o => build.Design.Installed(o.Part) &&
            (vehicle.Charges ?? vehicle.PayloadCharges.FirstOrDefault(s =>
                s?.Part == o.Part && s.Load == o.Effect.Load.Name)?.Charges ?? o.Charges) > 0);
        if (!loaded) return null;
        bool allowed = scenario.Permissions.Any(p => p.Allowed && p.Key.Endpoint == vehicle.Vehicle &&
            p.Key is { Kind: PermissionKind.Candidate, Function: FunctionKind.Payload });
        string grant = allowed ? "Допуск есть." : "Допуск не выдан.";
        return $"«{vehicle.Vehicle}» · Нагрузкой на старте никто не управляет. {grant} Все настройки → Управление";
    }

    private void Assign(Selection? request, Build build)
    {
        var plan = scenario;
        var current = request?.Vehicle;
        PlacementAssessment Check()
        {
            if (request != null) return Inspect(request, build);
            if (current == null || selection != null || pendingFields || !ReferenceEquals(plan, scenario) ||
                !ReferenceEquals(build, baseline) || !CanAssignCopy)
                return new(null, "Подготовка или сборка изменилась. Выберите машину заново.", []);
            return PlacementAssessment.Inspect(plan, current, build, ReadyBuilds);
        }

        var initial = request == null ? null : Check();
        if (initial?.Rejection is { } reason) { SelectionProblem(reason); return; }
        if (current != null && ReferenceEquals(initial?.Result, scenario)) { Go(AtlasPage.Setup); return; }
        string Version(Build b) => ModelName(b) is { } model ? $"{Caption(b)}   /   {model}" : Caption(b);
        string Previous(Placement v) => PinnedBuild(v) is { } b ? Version(b) : $"Не найдена · {v.BuildId} · в. {v.Version}";

        bool staged = request?.Stage != null;
        var dialog = new ConfirmationDialog
        {
            Title = staged ? "Выбрать сборку для размещения?" : "Назначить сборку?",
            CancelButtonText = "Отмена", OkButtonText = "Назначить"
        };
        var accept = dialog.GetOkButton();
        var content = new VBoxContainer();
        content.AddThemeConstantOverride("separation", 8);
        var comparison = new Control { CustomMinimumSize = new(832, 246) };
        var preview = A.DialogText(832, request == null ? 144 : 164);
        preview.Name = "AssignmentDetails";
        preview.FocusMode = FocusModeEnum.All;
        if (request == null)
        {
            var list = new ItemList { Name = "Recipients", CustomMinimumSize = new(832, 82), FixedColumnWidth = 792 };
            list.AddThemeFontOverride("font", A.Body);
            list.AddThemeFontSizeOverride("font_size", 16);
            list.AddThemeConstantOverride("v_separation", 10);
            list.AddThemeStyleboxOverride("panel", Box(A.White));
            StylePartRows(list, Box(A.Deep));
            foreach (var v in plan.Vehicles)
            {
                string row = $"{TeamPresentation.Name(plan.SideOf(v.Vehicle))} · {v.Vehicle}   /   {Previous(v)}";
                list.SetItemTooltip(list.AddItem(row), row);
            }
            list.ItemSelected += i =>
            {
                current = plan.Vehicles[i];
                Preview(Check());
            };
            content.AddChild(list);
        }
        content.AddChild(preview);
        content.AddChild(comparison);
        var effect = new ColorRect { Color = A.Warm, CustomMinimumSize = new(832, 52) };
        string consequence = staged
            ? "Сборка появится в форме размещения. Нажмите «Применить», чтобы добавить машину в сценарий."
            : "Без подтверждения другой черновик не заменим. Сохранённые сценарии и бой не изменятся.\n" +
                (request == null ? "Сначала открыть черновик — «Отмена» → «Подготовка» → «Вернуть черновик»."
                    : "Вернуть прежнюю сборку можно кнопкой «Отменить правку».");
        var note = A.Text(consequence, 15, A.Ink);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        A.Place(effect, note, 12, 0, 808, 52);
        content.AddChild(effect);
        Preview(initial);

        void Preview(PlacementAssessment? check)
        {
            bool same = current != null && ReferenceEquals(check?.Result, plan);
            accept.Disabled = check == null || check.Rejection != null || same;
            string? notice = current != null && !accept.Disabled ? PayloadNotice(current, build) : null;
            dialog.OkButtonText = staged ? "Выбрать для формы" :
                notice != null || check?.Warnings.Length > 0 ? "Всё равно назначить" : "Назначить сборку";

            preview.Clear();
            Empty(comparison);
            var details = new List<string>();
            Label Line(Control parent, string text, int x, int y, int w, int h, int size, Color ink, bool bold = false)
            {
                var label = A.Text(text, size, ink, bold);
                label.ClipText = true;
                label.MaxLinesVisible = 1;
                label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                label.MouseFilter = MouseFilterEnum.Pass;
                label.TooltipText = text;
                if ((bold ? A.Bold : A.Body).GetStringSize(text, fontSize: size).X > w) details.Add(text);
                return A.Place(parent, label, x, y, w, h);
            }

            string slot = current != null ? $"Машина · {TeamPresentation.Name(plan.SideOf(current.Vehicle))} · {current.Vehicle}" :
                staged ? $"Новая машина · {request!.Caption}" : "Выберите машину в списке";
            Line(comparison, slot, 0, 0, 287, 26, 18, A.Ink, true).Name = "AssignmentSlot";
            Line(comparison, planName.Text, 300, 0, 294, 26, 16, A.Muted);
            Line(comparison, $"Ваша роль · {(plan.PlayerSide == null ? "Исследователь" : TeamPresentation.Name(plan.PlayerSide))}", 600, 0, 232, 26, 15, A.Teal, true)
                .HorizontalAlignment = HorizontalAlignment.Right;

            AssignmentEstimate? prices = null;
            if (check?.Result is { } next)
            {
                string total = PreviewCost(() =>
                {
                    prices = AssignmentPrices(current, build, next);
                    var (team, oldPrice, newPrice, _, _) = prices;
                    return $"Смета стороны «{TeamPresentation.Name(team)}»     {oldPrice.Total} → {PlanTotal(newPrice)}   ({newPrice.Delta(oldPrice):+0;-0;0} кр.)";
                });
                Line(comparison, total, 0, 211, 832, 34, 18, prices?.After.Affordable == true ? A.Deep : A.Rust, true)
                    .Name = "AssignmentTotal";
            }

            void Card(bool selected, Build? machine, long? amount, PlacementAssessment? assessment)
            {
                var card = A.Place(comparison, new ColorRect { Color = selected ? A.Sage : A.White },
                    selected ? 422 : 0, 34, 410, 172);
                card.Name = selected ? "AssignmentAfter" : "AssignmentBefore";
                string heading = !selected ? "СЕЙЧАС" : staged ? "ДЛЯ ФОРМЫ" : accept.Disabled ? "ВЫБРАНО" : "ПОСЛЕ НАЗНАЧЕНИЯ";
                Line(card, heading, 14, 5, 190, 26, 14, selected ? A.Teal : A.Muted, true);
                if (machine == null)
                {
                    string empty = current != null ? Previous(current) : staged ? "Новый экземпляр" : "Машина не выбрана";
                    Line(card, empty, 14, 50, 382, 46, 16, A.Muted);
                    return;
                }
                Line(card, amount == null ? "Цена неизвестна" : $"{amount} кр.", 210, 5, 186, 26, 17, A.Ink, true)
                    .HorizontalAlignment = HorizontalAlignment.Right;
                A.Place(card, MachinePortrait.Create(machine), 12, 31, 100, 78);
                var name = Line(card, RosterVersion(machine), 120, 33, 276, 29, 18, A.Ink, true);
                name.TooltipText = Version(machine);
                if (ModelName(machine) is { } origin)
                {
                    var model = Line(card, origin, 120, 63, 276, 41, 14, A.Muted);
                    model.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                    model.MaxLinesVisible = 2;
                }
                A.Place(card, new ColorRect { Color = A.Rule }, 14, 110, 382, 1);
                var (speed, range, charges) = EquipmentCatalog.Nominal(machine);
                string drive = speed == null ? "ход —" : $"до {speed:0.##} м/с";
                string view = range == null ? "обзор —" : $"обзор до {range:0.##} м";
                string stock = charges == null ? "заряды —" : $"зарядов {charges}";
                Line(card, $"По штату · {drive} · {view} · {stock}", 14, 115, 382, 24, 14, A.Muted);
                Line(card, "Старт · " + (EquipmentGuide.StartupSummary(assessment?.Startup) ?? "нет оценки функций"), 14, 140, 382, 24, 14, A.Ink, true);
            }
            var previous = current == null ? null : PinnedBuild(current);
            var before = previous == null ? null : same ? check : PlacementAssessment.Inspect(plan, current!, previous, ReadyBuilds);
            Card(false, previous, prices?.Current, before);
            Card(true, build, prices?.Selected, check);

            void Lead(string text, bool strong = false, Color? color = null)
            {
                if (strong) preview.PushFont(A.Bold);
                if (color != null) preview.PushColor(color.Value);
                preview.AddText(text + "\n");
                if (color != null) preview.Pop();
                if (strong) preview.Pop();
            }
            if (current != null)
                Lead($"Для «{TeamPresentation.Name(plan.SideOf(current.Vehicle))} · {current.Vehicle}»", true, A.Teal);
            else if (staged) Lead($"Для «{request!.Caption}»", true, A.Teal);
            if (check != null && EquipmentGuide.StartupConsequence(build, check) is { } consequence)
                Lead(consequence, true, check.GoalAvailableAtStart == false ? A.Rust : A.Teal);
            var source = supplied.Builds.Any(b => ReferenceEquals(b, build))
                ? build.Origin == null ? EquipmentSource.Example : EquipmentSource.Field : EquipmentSource.Published;
            Lead(EquipmentGuide.Describe(build, source));
            if (previous != null && !same) Lead(EquipmentGuide.Changes(previous, build), color: A.Teal);
            preview.AddText("\n");

            if (check == null)
                preview.AddText(plan.Vehicles.Length == 0 ? "В подготовке нет машин. Сначала добавьте машину в разделе «Подготовка»." :
                    "Выберите в списке машину, у которой нужно заменить сборку.");
            else if (check.Rejection != null) preview.AddText(check.Rejection);
            else if (same) preview.AddText("Эта версия уже назначена.");
            else
            {
                if (current != null)
                {
                    preview.PushFont(A.Bold);
                    preview.AddText($"Назначения в начале боя · {InitialDuties(current).Summary}\n");
                    preview.Pop();
                    if (notice != null) preview.AddText(notice + "\n");
                    if (check.GoalAvailableAtStart == null && check.GoalHint != null)
                        preview.AddText(check.GoalHint + "\n");
                    preview.AddText("Изменится только сборка этой машины. Назначения, указания и цели сохранятся.\n");
                    preview.AddText(LocalPreview);
                }
                else preview.AddText("До размещения состояние машины неизвестно. В смете учтён штатный запас.");
                if (notice != null) preview.AddText("\n" + PayloadHelp);
                if (check.Warnings.Length > 0) preview.AddText("\n• " + string.Join("\n• ", check.Warnings));
                if (HasWorkshopChanges) preview.AddText("\nПравки рабочей копии в конструкторе не входят в эту версию.");
                preview.AddText("\nРазмещение, связь и снабжение проверяются при открытии боя.");
            }
            foreach (string detail in details) preview.AddText("\n" + detail);
            preview.ScrollToLine(0);
        }

        dialog.Confirmed += () =>
        {
            var final = Check();
            if (final.Rejection != null) { SelectionProblem(final.Rejection); return; }
            if (request == null)
            {
                if (ReferenceEquals(final.Result, plan)) return;
                Go(AtlasPage.Setup);
                UpdatePlan(final.Result!, focus: current);
                planOverview.FindChild("OverviewVersion", true, false)?.CallDeferred(Control.MethodName.GrabFocus);
                return;
            }
            if (request.Stage != null) request.Stage(build);
            else UpdatePlan(final.Result!);
            Go(AtlasPage.Setup);
        };
        A.ShowDialog(this, dialog, content);
    }

    private void AssignPublished(Build published)
    {
        if (!CanAssignCopy || !ReferenceEquals(published, baseline))
        {
            SelectionProblem("Сначала сохраните текущую версию.");
            return;
        }
        if (scenario == null) Prepare();
        Assign(selection, published);
    }

    private void SelectionProblem(string reason) => A.ShowError(this, "Назначение не выполнено", reason);
}
