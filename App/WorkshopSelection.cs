using Godot;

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

    private string AssignmentCaption(Placement v) => PinnedBuild(v) is { } build
        ? AssignmentCaption(build) : $"Не найдена · {v.BuildId} · в. {v.Version}";

    private Button BuildPicker(string id, Placement? current, LineEdit? name = null, Action<Build>? stage = null,
        Color? ink = null)
    {
        var pinned = current == null ? null : PinnedBuild(current);
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        var titleLabel = AtlasUi.Text("", 14, ink ?? Ink, true);
        titleLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        titleLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        titleLabel.ClipText = true;
        titleLabel.AddThemeConstantOverride("line_spacing", 0);
        row.AddChild(titleLabel);
        var suffix = AtlasUi.Text("", 14, ink ?? Ink, true);
        row.AddChild(suffix);
        var button = Act("", Open, edit: current == null);
        button.Name = id;
        button.CustomMinimumSize = new(0, 37);
        button.AddChild(row);
        row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        row.OffsetLeft = 10;
        row.OffsetRight = -10;
        ShowVersion();
        return button;

        void ShowVersion()
        {
            titleLabel.Text = pinned?.Id ?? (current == null ? "Выбрать сборку" : $"Не найдена · {current.BuildId}");
            if (ModelName(pinned) is { } model) titleLabel.Text = $"{model}\n{titleLabel.Text}";
            int? version = pinned?.Version ?? current?.Version;
            suffix.Text = (version == null ? "" : $"в. {version}   ") + "→  Каталог";
            var choice = (Button)row.GetParent();
            choice.AccessibilityName = choice.TooltipText = $"{titleLabel.Text}  ·  {suffix.Text}";
        }

        void Open()
        {
            string vehicle = current?.Vehicle ?? name!.Text.Trim();
            string caption = $"{current?.Side ?? Side} · {(vehicle.Length == 0 ? "Новый экземпляр" : vehicle)}";
            FieldDomain? preferred = current == null || pinned == null ? null : pinned.Flight != null ? FieldDomain.Air :
                pinned.Design.Owner(FunctionKind.Drive) != null ? FieldDomain.Ground : FieldDomain.Device;
            selection = new(scenario, current, caption, id, current == null ? Stage : null, preferred);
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

    private CatalogTarget? SelectionTarget() => selection is { } request ?
        new(request.Caption, b => Inspect(request, b), b => Assign(request, b), request.Preferred) : null;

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
        var dialog = new ConfirmationDialog
        {
            Title = "Назначить сборку?", CancelButtonText = "Отмена", OkButtonText = "Назначить"
        };
        var content = new VBoxContainer();
        dialog.AddChild(content);
        var preview = new RichTextLabel { CustomMinimumSize = new(555, request == null ? 328 : 270), SelectionEnabled = true };
        if (request == null)
        {
            var heading = $"Подготовка · {planName.Text}   /   {AssignmentCaption(build)}";
            content.AddChild(new Label { Text = heading, TooltipText = heading, ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis });
            var list = new ItemList { Name = "Recipients", CustomMinimumSize = new(555, 125), FixedColumnWidth = 525 };
            list.AddThemeConstantOverride("v_separation", 10);
            foreach (var v in plan.Vehicles)
            {
                string row = $"{v.Side} · {v.Vehicle}   /   {AssignmentCaption(v)}";
                list.SetItemTooltip(list.AddItem(row), row);
            }
            list.ItemSelected += i =>
            {
                current = plan.Vehicles[i];
                Preview(Check());
            };
            content.AddChild(list);
            preview.Text = plan.Vehicles.Length > 0 ? "Выберите машину, у которой нужно заменить сборку." :
                "В подготовке нет машин. Сначала добавьте машину в разделе «Подготовка».";
            dialog.GetOkButton().Disabled = true;
        }
        content.AddChild(preview);
        if (initial != null) Preview(initial);

        void Preview(PlacementAssessment check)
        {
            bool same = current != null && ReferenceEquals(check.Result, plan);
            dialog.GetOkButton().Disabled = check.Rejection != null || same;
            dialog.OkButtonText = check.Warnings.Length > 0 ? "Всё равно назначить" : "Назначить";
            string caption = request?.Caption ?? $"{current!.Side} · {current.Vehicle}";
            string text = $"{caption}  →  {AssignmentCaption(build)}\n\n";
            if (check.Rejection != null) text += check.Rejection;
            else if (same) text += "Эта версия уже назначена.";
            else
            {
                if (current == null)
                    text += "Состояние до размещения неизвестно. Сборка появится в форме. Чтобы добавить экземпляр, примените изменения.";
                else text += $"Заменит «{AssignmentCaption(current)}» только у этой машины. Назначения и цели сохранятся.";
                if (request == null || plan.Budget != null) text += "\n\n" + AssignmentCost(current, build, check.Result!);
                if (request == null)
                    text += "\n\nНазначение перезапишет черновик подготовки. Если нужен прежний, выберите «Отмена» → «Подготовка» → «Вернуть черновик». Сохранённые сценарии и текущий бой не изменятся.";
                var notice = current == null ? null : PayloadNotice(current, build);
                if (notice != null)
                {
                    text += "\n" + notice;
                    dialog.OkButtonText = "Всё равно назначить";
                }
                if (check.GoalHint != null)
                {
                    text += (notice == null ? "\n\n" : "\n") + check.GoalHint;
                    if (check.Startup != null) text += "\n" + check.Startup;
                    text += "\n" + LocalPreview;
                }
                if (notice != null) text += "\n\n" + PayloadHelp;
                if (check.Warnings.Length > 0) text += "\n\n• " + string.Join("\n• ", check.Warnings);
                if (HasWorkshopChanges) text += "\n\nПравки рабочей копии в конструкторе не входят в эту версию.";
                text += "\n\nРазмещение, связь и снабжение проверяются при открытии боя.";
            }
            preview.Text = text;
            preview.ScrollToLine(0);
        }

        AddChild(dialog);
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            dialog.QueueFree();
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
        dialog.PopupCentered();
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

    private void SelectionProblem(string reason)
    {
        var dialog = new AcceptDialog { Title = "Назначение не выполнено", DialogText = reason };
        AddChild(dialog);
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
    }
}
