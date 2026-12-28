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
            string caption = $"{current?.Side ?? Side} · {(vehicle.Length == 0 ? "Новый экземпляр" : vehicle)}";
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

        var dialog = new ConfirmationDialog
        {
            Title = "Назначить сборку?", CancelButtonText = "Отмена", OkButtonText = "Назначить"
        };
        var accept = dialog.GetOkButton();
        var content = new VBoxContainer();
        content.AddThemeConstantOverride("separation", 12);
        var preview = A.DialogText(740, 380);
        if (request == null)
        {
            var list = new ItemList { Name = "Recipients", CustomMinimumSize = new(740, 98), FixedColumnWidth = 696 };
            list.AddThemeFontOverride("font", A.Body);
            list.AddThemeFontSizeOverride("font_size", 16);
            list.AddThemeConstantOverride("v_separation", 10);
            list.AddThemeStyleboxOverride("panel", Box(A.White));
            StylePartRows(list, Box(A.Deep));
            foreach (var v in plan.Vehicles)
            {
                string row = $"{v.Side} · {v.Vehicle}   /   {Previous(v)}";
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
        Preview(initial);

        void Preview(PlacementAssessment? check)
        {
            bool same = current != null && ReferenceEquals(check?.Result, plan);
            accept.Disabled = check == null || check.Rejection != null || same;
            dialog.OkButtonText = check?.Warnings.Length > 0 ? "Всё равно назначить" : "Назначить";
            preview.Clear();
            preview.AddText($"Сценарий · {planName.Text}     /     Ваша роль · {plan.PlayerSide ?? "Исследователь"}\n");
            if (current != null)
            {
                preview.AddText($"Машина · {current.Side} · {current.Vehicle}     /     На старте · {InitialDuties(current).Summary}\n");
                preview.AddText($"Сейчас · {Previous(current)}\n");
            }
            else if (request != null) preview.AddText($"Новая машина · {request.Caption}\n");
            preview.PushFont(A.Bold);
            preview.PushColor(A.Teal);
            preview.AddText($"Новая сборка · {Version(build)}\n");
            preview.Pop();
            preview.Pop();
            if (check == null)
            {
                preview.AddText(plan.Vehicles.Length > 0 ? "\nВыберите в списке машину, у которой нужно заменить сборку." :
                    "\nВ подготовке нет машин. Сначала добавьте машину в разделе «Подготовка».");
                return;
            }
            string text = "";
            if (check.Rejection != null) text += check.Rejection;
            else if (same) text += "Эта версия уже назначена.";
            else
            {
                if (current == null)
                    text += "Состояние до размещения неизвестно. Сборка появится в форме. Чтобы добавить экземпляр, примените изменения.";
                else text += "Сборка сменится только у этой машины. Назначения, указания и цели сохранятся.";
                if (current != null || plan.Budget != null) text += "\nСмета стороны " + AssignmentCost(current, build, check.Result!);
                if (request == null)
                    text += "\n\nДля замены другого черновика потребуется подтверждение. Чтобы сначала открыть его, выберите «Отмена» → «Подготовка» → «Вернуть черновик». Сохранённые сценарии и текущий бой не изменятся.";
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
            preview.AddText(text);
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
