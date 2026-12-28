using Godot;

namespace Nrtk;

public partial class Workshop
{
    private sealed record Selection(Scenario Plan, Placement? Vehicle, string Caption, string ButtonName,
        Action<Build>? Stage, FieldDomain? Preferred);

    private Selection? selection;
    private string? TargetCaption => selection?.Caption;

    private Button BuildPicker(string id, Placement? current, LineEdit? name = null, Action<Build>? stage = null,
        Color? ink = null)
    {
        var pinned = current == null ? null : supplied.Builds.Concat(versions.Builds)
            .FirstOrDefault(b => b.Id == current.BuildId && b.Version == current.Version);
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        var titleLabel = AtlasUi.Text("", 14, ink ?? Ink, true);
        titleLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        titleLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        titleLabel.ClipText = true;
        row.AddChild(titleLabel);
        var suffix = AtlasUi.Text("", 14, ink ?? Ink, true);
        row.AddChild(suffix);
        var button = Act("", Open, edit: current == null);
        button.Name = id;
        button.AddChild(row);
        row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        row.OffsetLeft = 10;
        row.OffsetRight = -10;
        ShowVersion();
        return button;

        void ShowVersion()
        {
            titleLabel.Text = pinned?.Id ?? (current == null ? "Выбрать сборку" : $"Не найдена · {current.BuildId}");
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
        new(request.Caption, b => Inspect(request, b).Rejection, b => Assign(request, b), request.Preferred) : null;

    private PlacementAssessment Inspect(Selection request, Build build)
    {
        if (!ReferenceEquals(selection, request) || !ReferenceEquals(scenario, request.Plan))
            return new(null, "Сценарий изменился. Выберите машину заново.", []);
        if (request.Vehicle != null) return PlacementAssessment.Inspect(scenario, request.Vehicle, build, ReadyBuilds);
        return ReadyBuilds.Any(b => ReferenceEquals(b, build)) ? new(scenario, null, []) :
            new(null, "Нужна сохранённая версия сборки.", []);
    }

    private void Assign(Selection request, Build build)
    {
        var check = Inspect(request, build);
        if (check.Rejection != null) { SelectionProblem(check.Rejection); return; }
        var current = request.Vehicle;
        if (current != null && ReferenceEquals(check.Result, scenario)) { Go(AtlasPage.Setup); return; }
        var text = $"{request.Caption}\n{Caption(build)}\n\n";
        if (current == null) text += "Сборка появится в форме. Чтобы добавить экземпляр, примените изменения.";
        else text += $"Заменит «{current.BuildId} · в. {current.Version}» только у этой машины. Назначения и цели сохранятся.";
        if (scenario.Budget != null) text += "\n\n" + AssignmentCost(current, build, check.Result!);
        if (check.Warnings.Length > 0) text += "\n\n• " + string.Join("\n• ", check.Warnings);
        if (HasWorkshopChanges) text += "\n\nПравки рабочей копии в конструкторе не входят в эту версию.";
        text += "\n\nРазмещение, связь и снабжение проверяются при открытии боя.";
        var dialog = new ConfirmationDialog
        {
            Title = "Назначить сборку?", CancelButtonText = "Отмена",
            OkButtonText = check.Warnings.Length > 0 ? "Всё равно назначить" : "Назначить"
        };
        dialog.AddChild(new RichTextLabel { Text = text, CustomMinimumSize = new(532, 270) });
        AddChild(dialog);
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            dialog.QueueFree();
            var final = Inspect(request, build);
            if (final.Rejection != null) { SelectionProblem(final.Rejection); return; }
            if (request.Stage != null) request.Stage(build);
            else UpdatePlan(final.Result!);
            Go(AtlasPage.Setup);
        };
        dialog.PopupCentered();
    }

    private void AssignPublished(Build published)
    {
        if (selection == null || HasWorkshopChanges || !ReferenceEquals(published, baseline))
        {
            SelectionProblem("Выберите машину в подготовке и сохраните текущую версию.");
            return;
        }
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
