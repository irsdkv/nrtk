using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private (ActorProfile? Driver, string? Problem) DestinationDriver(Placement vehicle)
    {
        var assigned = scenario.Functions.Where(f => f.Vehicle == vehicle.Vehicle && f.Function == FunctionKind.Drive).ToArray();
        if (assigned.Length != 1 || assigned[0].Actor == null)
            return (null, assigned.Length > 1 ? "У машины несколько исходных назначений на движение. Проверьте управление."
                : "Движение этой машины никому не назначено.");
        var driver = scenario.Actors.FirstOrDefault(a => a.Actor == assigned[0].Actor);
        if (driver == null) return (null, "Участник, назначенный на движение, не найден. Проверьте управление.");
        if (driver.Role is not (ActorRole.Operator or ActorRole.Onboard))
            return (driver, $"Участник «{driver.Actor}» имеет роль «{Organization.RoleName(driver.Role)}». Прямое движение выполняет оператор или бортовой участник.");
        if (driver.Vehicle != vehicle.Vehicle)
            return (driver, $"Основная машина участника «{driver.Actor}» — «{driver.Vehicle}». Его исходная точка относится к ней. Проверьте управление выбранной машиной.");
        return (driver, null);
    }

    private void PreparationDestination(Placement vehicle, PositionMap map)
    {
        if (PinnedBuild(vehicle) is { Flight: null } build && build.Design.Owner(FunctionKind.Drive) == null) return;
        var (driver, problem) = DestinationDriver(vehicle);
        if (problem == null)
        {
            map.Proposal = driver!.Destination;
            map.ProposalLabel = "Цель движения по плану";
            map.Draw += () => DrawDestination(map, vehicle);
        }
        var button = Link($"Куда вести «{vehicle.Vehicle}»…", () => ShowPreparationDestination(vehicle), 400, 591, 332, 34);
        button.Name = "PlanDestination";
        button.AddThemeFontSizeOverride("font_size", 14);
        button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        button.TooltipText = problem ?? $"Машина «{vehicle.Vehicle}» · движением управляет «{driver!.Actor}»\n" +
            "Цель движения по плану · " + PositionMap.Location(driver.Destination);
        A.Paint(button, AtlasAction.Secondary);
    }

    private static void DrawDestination(PositionMap map, Placement vehicle)
    {
        if (map.Proposal is not { } point) return;
        var start = MapPixel(map.Terrain, map.Size, vehicle.Start.Position);
        var target = MapPixel(map.Terrain, map.Size, point);
        if (vehicle.Mount == null) map.DrawDashedLine(start, target, A.Ink, 2, 6, true);
        map.DrawCircle(target, 7, A.White);
        map.DrawCircle(target, 5, A.Gold);
        map.DrawCircle(target, 7, A.Ink, false, 1, true);
    }

    private void ShowPreparationDestination(Placement vehicle)
    {
        if (!FieldsReady()) return;
        var (driver, problem) = DestinationDriver(vehicle);
        if (problem != null)
        {
            var explanation = new VBoxContainer { CustomMinimumSize = new(600, 0) };
            explanation.AddThemeConstantOverride("separation", 14);
            var text = A.Text(problem, 16, A.Ink);
            text.CustomMinimumSize = new(600, 0);
            text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            explanation.AddChild(text);
            var notice = new AcceptDialog { Name = "DestinationUnavailable", Title = $"Машина «{vehicle.Vehicle}»", OkButtonText = "Закрыть" };
            explanation.AddChild(Act("Роли и управление…", () =>
            {
                ClosePreparationDialog(notice);
                var actor = driver ?? scenario.Actors.FirstOrDefault(a => a.Vehicle == vehicle.Vehicle);
                if (actor != null) ShowPlanDetails(5, actor: actor);
                else ShowPlanDetails(0, 3);
            }));
            A.ShowDialog(this, notice, explanation, "ЦЕЛЬ ДВИЖЕНИЯ ПО ПЛАНУ");
            return;
        }

        var actor = driver!;
        var plan = scenario;
        var terrain = new Terrain(plan.Map);
        var point = actor.Destination;
        var dialog = new ConfirmationDialog
        {
            Name = "DestinationDialog", Title = "Цель движения по плану",
            OkButtonText = "Применить точку", CancelButtonText = "Отмена"
        };
        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 20);
        var map = PositionsMap(terrain, vehicle, 420, selectVehicle: false);
        map.Name = "DestinationMap";
        map.ProposalLabel = "Выбранная цель движения";
        map.MouseDefaultCursorShape = CursorShape.Cross;
        map.MouseFilter = MouseFilterEnum.Stop;
        map.TooltipText = "Щёлкните по цели движения. План изменится только после «Применить точку».";
        map.Draw += () => DrawDestination(map, vehicle);
        columns.AddChild(map);
        var details = new VBoxContainer { CustomMinimumSize = new(420, 0) };
        details.AddThemeConstantOverride("separation", 12);
        columns.AddChild(details);
        Label Caption(string value, string name = "", int size = 15, bool strong = false, Color? color = null)
        {
            var label = A.Text(value, size, color ?? A.Ink, strong);
            if (name.Length > 0) label.Name = name;
            label.CustomMinimumSize = new(420, 0);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            details.AddChild(label);
            return label;
        }
        Caption($"Машина «{vehicle.Vehicle}»", "DestinationVehicle", 19, true);
        Caption($"Движением управляет «{actor.Actor}»", "DestinationDriver", 16, true);
        Caption("Точка из плана · " + PositionMap.Location(actor.Destination), "DestinationOriginal", color: A.Muted);
        var selected = Caption("", "DestinationSelected", 17, true, A.Teal);
        Caption("Укажите цель на карте. Стартовая позиция машины не изменится.");
        var restoreRow = new HBoxContainer();
        details.AddChild(restoreRow);
        Caption("Устав, задачи и указания сохранятся и могут задавать другой путь.", "DestinationPriority", color: A.Muted);
        if (actor.Directive != null)
            Caption($"У «{actor.Actor}» есть исходное указание. Оно не изменится. Для его правки сначала примените точку или отмените выбор.", "DestinationDirective", color: A.Rust);
        if (actor.Program.External)
            Caption("Точку прочитает подключённая программа участника. Она определяет, как её использовать.", color: A.Muted);
        Caption("Цель задаёт направление движения. Препятствия машина не обходит сама.", color: A.Muted);
        var status = Caption("До применения точка остаётся только в этом окне.", "DestinationStatus", 14, color: A.Muted);
        var restore = A.ActionButton("Вернуть точку из плана", () => Pick(actor.Destination), AtlasAction.Secondary);
        restore.Name = "DestinationRestore";
        restore.CustomMinimumSize = new(0, 38);
        restore.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        restore.Disabled = true;
        restore.Pressed += () => restore.Disabled = true;
        restoreRow.AddChild(restore);
        bool Current() => GodotObject.IsInstanceValid(dialog) && dialog.Visible && setup.IsVisibleInTree() &&
            !planEditor.Visible && ReferenceEquals(plan, scenario);
        void Pick(Point next)
        {
            point = next;
            map.Proposal = point;
            selected.Text = "Выбранная цель · " + PositionMap.Location(point);
            status.Text = "До применения точка остаётся только в этом окне.";
            status.AddThemeColorOverride("font_color", A.Muted);
            map.QueueRedraw();
        }
        Pick(point);
        map.GuiInput += input =>
        {
            if (!Current() || input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
            Pick(map.ClickPoint(click.Position));
            restore.Disabled = point == actor.Destination;
            map.AcceptEvent();
        };
        dialog.Confirmed += () =>
        {
            Scenario? edited = null;
            try
            {
                if (!Current()) throw new InvalidDataException("План изменился. Закройте окно и выберите машину заново. Точка не применена.");
                if (!terrain.Contains(point)) throw new InvalidDataException("Цель движения должна находиться в пределах карты. Выберите другую точку.");
                if (point != actor.Destination)
                {
                    var next = actor with { Destination = point };
                    Operators.Validate(next);
                    edited = plan with { Actors = plan.Actors.Select(a => a.Actor == actor.Actor ? next : a).ToArray() };
                    Organization.Validate(edited);
                }
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException)
            {
                status.Text = error.Message;
                status.AddThemeColorOverride("font_color", A.Rust);
                return;
            }
            // The ordinary updater may ask before replacing another saved draft.
            ClosePreparationDialog(dialog);
            if (edited != null) UpdatePlan(edited);
        };
        A.ShowDialog(this, dialog, columns, "ПОДГОТОВКА · ВЫБРАННАЯ МАШИНА", closeOnConfirm: false);
    }
}
