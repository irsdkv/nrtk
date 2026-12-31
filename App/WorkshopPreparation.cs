using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    internal void PrepareOpening(string? player, bool exercise)
    {
        if (!FieldsReady()) return;
        if (exercise) LoadPreset(0, Terrain.Id, player);
        else LoadPlan(new(PreparedBattles.GroveTitle,
            PreparedBattles.Grove(Battle.ReadPreset("pass"), new(supplied.Format, ReadyBuilds), player)));
    }

    private static string DurationCaption(long us)
    {
        long hours = us / 3_600_000_000;
        long minutes = us / 60_000_000 % 60;
        decimal seconds = us % 60_000_000 / 1_000_000m;
        List<string> parts = [];
        if (hours > 0) parts.Add($"{hours} ч");
        if (minutes > 0) parts.Add($"{minutes} мин");
        if (seconds > 0 || parts.Count == 0) parts.Add($"{seconds:0.######} с");
        return string.Join(" ", parts);
    }

    private FieldDomain? PreparationKind(Placement vehicle) => PinnedBuild(vehicle) is not { } build ? null :
        build.Flight != null ? FieldDomain.Air : build.Design.Owner(FunctionKind.Drive) != null
            ? FieldDomain.Ground : FieldDomain.Device;

    private void PreparationStep(Placement? current, Placement? missing, ActorProfile? disconnected, string? budgetProblem)
    {
        string text;
        string action;
        Action open;
        string? audience = null;
        bool repair = missing != null || disconnected != null || budgetProblem != null;
        if (missing != null)
        {
            text = $"«{missing.Vehicle}» · нет сборки «{missing.BuildId}» в. {missing.Version}.";
            action = "Выбрать сборку  →";
            open = () => ChoosePreparationEquipment(missing);
        }
        else if (disconnected != null)
        {
            text = $"Для участника «{disconnected.Actor}» ещё не подключена программа.";
            action = "Подключить программу  →";
            open = () => ShowPlanDetails(7, actor: disconnected);
        }
        else if (budgetProblem != null)
        {
            text = budgetProblem;
            action = "Исправить состав…";
            open = () =>
            {
                if (!FieldsReady()) return;
                SelectSide(scenario.Budget!.Side);
                ShowPlanDetails(0, 3);
            };
        }
        else
        {
            var team = scenario.PlayerSide ?? Side;
            var scout = scenario.Actors.FirstOrDefault(a => a.Side == team && a.Program.AcceptsText && a.Division == "Разведка" &&
                scenario.Vehicles.Any(v => v.Vehicle == a.Vehicle && !InReserve(v) && PreparationKind(v) == FieldDomain.Ground));
            var actor = scout ?? scenario.Actors.FirstOrDefault(a => a.Side == team && a.Program.AcceptsText && a.Division == "Разведка" &&
                scenario.Vehicles.Any(v => v.Vehicle == a.Vehicle && PreparationKind(v) == FieldDomain.Air))
                ?? scenario.Actors.FirstOrDefault(a => a.Side == team && a.Program.AcceptsText);
            if (scenario.PlayerSide == null)
            {
                text = "Исследователю доступны исходные планы обеих сторон.";
                action = "Посмотреть участников  →";
                open = ShowPreparationActors;
            }
            else if (actor != null)
            {
                bool recon = actor.Division == "Разведка";
                text = scout != null ? "Перед стартом проверьте маршруты и задачи отряда. Разведчику можно задать другой подход."
                    : recon ? "Перед стартом проверьте маршруты и задачи отряда. Можно дать разведчику исходное указание."
                    : "Перед стартом проверьте маршруты и задачи отряда. Можно дать участнику исходное указание.";
                action = scout != null ? "Маршрут разведчика…" : $"Указание · {actor.Actor}  →";
                audience = $"Участник «{actor.Actor}» · машина «{actor.Vehicle}»";
                open = () => ShowInitialDirective(actor, chooseApproach: scout != null);
            }
            else
            {
                text = "Проверьте состав или начните с исходным планом. Бой откроется на паузе.";
                action = "Посмотреть всю команду  →";
                open = () => ShowPreparationRoster(null);
            }
        }
        var hint = CaptionAt(text, 24, 125, 800, 25, 14, repair);
        hint.Name = "PlanNextStep";
        hint.AddThemeColorOverride("font_color", repair ? A.Rust : A.Muted);
        var button = Link(action, open, 832, 124, 304, 27);
        button.Name = "PlanFirstAction";
        button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        if (scenario.PlayerSide != null && !repair)
            button.TooltipText = audience + "\n" + text;
        button.AddThemeFontSizeOverride("font_size", 13);
        A.Paint(button, AtlasAction.Link);
    }

    private void PreparationMap(Placement? current)
    {
        var terrain = new Terrain(scenario.Map);
        A.Place(planOverview, new ColorRect { Color = A.Pale }, 24, 152, 720, 522);
        double scale = Math.Min(720d / terrain.Width, 522d / terrain.Height);
        int extent = (int)Math.Round(Math.Max(terrain.Width, terrain.Height) * scale);
        var map = PositionsMap(terrain, current, extent, selectVehicle: true);
        map.Position = new(24 + (720 - map.Size.X) / 2, 152 + (522 - map.Size.Y) / 2);
        planOverview.AddChild(map);
        A.Place(planOverview, new ColorRect { Color = A.White }, 36, 164, 313, 33);
        CaptionAt("План развёртывания · обе стороны", 46, 164, 293, 33, 13, true);
        if (scenario.Vehicles.Any(v => InReserve(v) && v.Mount == null && terrain.Contains(v.Start.Position)))
        {
            A.Place(planOverview, new ColorRect { Color = A.White }, 36, 204, 174, 29);
            var reserve = CaptionAt("□ Вход резерва", 46, 204, 154, 29, 13);
            reserve.Name = "ReserveEntryLegend";
            reserve.TooltipText = "Квадрат отмечает точку входа машины из резерва. Это не её текущее положение.";
        }
        var geography = Link($"{terrain.Name} · {terrain.Width} × {terrain.Height} м  ›",
            () => ShowPlanDetails(0), 40, 597, current == null ? 630 : 350, 25);
        geography.Name = "OverviewMap";
        geography.Alignment = HorizontalAlignment.Left;
        geography.AddThemeFontSizeOverride("font_size", 13);
        A.Paint(geography, AtlasAction.Link);
        if (current != null) PreparationDestination(current, map);
        var scenarios = Link("Сценарии и сохранения  ›", ShowPreparationScenarios, 36, 632, 209, 32);
        scenarios.Name = "PlanScenarios";
        A.Paint(scenarios, AtlasAction.Secondary);
        if (scenario.Contest != null && scenario.Actors.All(a => a.Role != ActorRole.Commander))
        {
            var terra = Link("Командиры Terra…", ConfirmTerra, 558, 632, 174, 32);
            terra.Name = "PlanTerra";
            terra.TooltipText = "Автономные стороны: Terra high и выбранные им лейтенанты Terra medium через Codex CLI.";
            A.Paint(terra, AtlasAction.Secondary);
        }
        var mapChoice = Link("Время и среда  ›", () => ShowPlanDetails(0, 1), 406, 632, 143, 32);
        mapChoice.Name = "PlanTime";
        A.Paint(mapChoice, AtlasAction.Secondary);
    }

    private void PreparationGoal()
    {
        A.Place(planOverview, new ColorRect { Color = A.Warm }, 764, 152, 372, 100);
        A.Place(planOverview, new ColorRect { Color = A.Gold }, 764, 152, 3, 100);
        var objective = CaptionAt(PreparationObjective(), 780, 159, 340, 54, 17, true);
        objective.Name = "PlanObjective";
        objective.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        objective.MaxLinesVisible = 3;
        objective.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var clock = CaptionAt(DurationCaption(scenario.DurationUs), 780, 217, 119, 27, 14, true);
        clock.Name = "PlanClock";
        var goal = scenario.Goals.FirstOrDefault(g => g.Side == scenario.PlayerSide) ?? scenario.Goals[side];
        int members = scenario.Vehicles.Count(v => v.Side == goal.Side && (goal.Vehicles == null || goal.Vehicles.Contains(v.Vehicle)));
        string caption = scenario.Contest?.Kind == BattleKind.Elimination && goal.Side == scenario.EndWhen
            ? "Кому дана задача" : "Машины для цели";
        var details = Link($"{caption} · {members}  ›", () => ShowPreparationRoster(null, goal), 910, 216, 210, 29);
        details.Name = "PlanRules";
        details.AddThemeFontSizeOverride("font_size", 13);
        A.Paint(details, AtlasAction.Link);
    }

    private string PreparationObjective()
    {
        var goal = scenario.Goals.FirstOrDefault(g => g.Side == scenario.PlayerSide) ?? scenario.Goals[side];
        bool attack = goal.Side == scenario.EndWhen;
        if (scenario.PlayerSide == null)
            return scenario.Contest?.Kind switch
            {
                BattleKind.Position or BattleKind.Endurance =>
                    $"Захват требует {scenario.Contest.CaptureSeconds} с без защитников. Оборона прерывает отсчёт.",
                BattleKind.Elimination => "Атака уничтожает выбранные платформы. Обороне достаточно сохранить одну.",
                BattleKind.Flag => "Атака доставляет флаг домой. Оборона не допускает доставки.",
                _ => "К концу боя каждой стороне нужна машина в своей зоне с работающей функцией."
            };
        return scenario.Contest?.Kind switch
        {
            BattleKind.Position => attack
                ? $"Захватите позицию на {scenario.Contest.CaptureSeconds} с подряд без защитников."
                : $"Удержите позицию. Не дайте завершить захват за {scenario.Contest.CaptureSeconds} с подряд.",
            BattleKind.Endurance => attack
                ? $"Займите позицию на {scenario.Contest.CaptureSeconds} с или уничтожьте все цели обороны."
                : "Сохраните хотя бы одну защищаемую машину и не отдайте позицию.",
            BattleKind.Flag => attack ? "Заберите флаг соперника и доставьте на свою базу."
                : "Не дайте соперникам доставить ваш флаг на свою базу.",
            BattleKind.Elimination => attack ? "Уничтожьте все выбранные платформы обороны."
                : "Сохраните хотя бы одну защищаемую платформу до конца боя.",
            _ => ClassicPreparationObjective(goal)
        };
    }

    private string ClassicPreparationObjective(Goal goal)
    {
        var ids = goal.Vehicles ?? scenario.Vehicles.Where(v => v.Side == goal.Side).Select(v => v.Vehicle).ToArray();
        string who = ids.Length == 1 ? $"«{ids[0]}»" : "одна из выбранных машин";
        string when = scenario.EndWhen == goal.Side ? "Для досрочной победы" : "К концу боя";
        string condition = goal.Function switch
        {
            FunctionKind.Payload => "Орудие работает, есть заряд.",
            FunctionKind.Drive => "Привод исправен.",
            FunctionKind.Camera => "Камера работает.",
            FunctionKind.Radio => "Радиостанция работает.",
            FunctionKind.Controller => "Контроллер работает.",
            _ => "Устройство работает."
        };
        return $"{when} {who} в зоне. {condition}";
    }

    private void PreparationRole()
    {
        for (int i = 0; i < 3; i++)
        {
            string? player = i == 2 ? null : scenario.Goals[i].Side;
            var button = Link((scenario.PlayerSide == player ? "✓ " : "") +
                (player == null ? "Исследователь" : TeamPresentation.For(player, TeamSides).Caption), () =>
            {
                if (player == scenario.PlayerSide) return;
                if (player != null) SelectSide(player);
                UpdatePlan(scenario with { PlayerSide = player });
            }, 764 + i * 125, 263, 122, 34, scenario.PlayerSide == player);
            button.Name = "PlanRole" + i;
            button.AddThemeFontSizeOverride("font_size", 13);
            button.TooltipText = "Ваша роль в бою · " + (player == null ? "Исследователь" : TeamPresentation.Name(player));
            if (player != null)
                button.AddThemeColorOverride("font_color", SideColor(player));
        }
    }

    private void ShowPreparationGoal()
    {
        var body = new VBoxContainer { CustomMinimumSize = new(670, 0) };
        body.AddThemeConstantOverride("separation", 12);
        var text = A.DialogText(670, 235);
        text.Name = "PlanGoals";
        if (scenario.Contest is { } contest) DescribeContest(text, contest);
        else DescribeClassic(text);
        body.AddChild(text);
        var help = A.Text("", 15, A.Muted);
        help.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        help.CustomMinimumSize = new(670, 60);
        if (scenario.PlayerSide is { } player)
        {
            if (!DriveHandoverHint(help, player)) SupplyHint(help, player);
        }
        else help.Text = "Исследователь видит обе стороны. В бою выберите участника, чтобы посмотреть сведения, доступные именно ему.";
        if (help.Text.Length > 0) body.AddChild(help);
        body.AddChild(A.Text("Длительность · " + DurationCaption(scenario.DurationUs), 15, A.Ink, true));
        if (scenario.Budget is { } budget)
            body.AddChild(A.Text("Бюджет · " + PreviewCost(() => PlanTotal(PlanQuote(scenario, budget.Side))), 15, A.Ink));
        var dialog = new AcceptDialog { Title = "Что считается успехом", OkButtonText = "Закрыть" };
        A.ShowDialog(this, dialog, body, "ПОДГОТОВКА · ПРАВИЛА");
    }

    private static void ClosePreparationDialog(AcceptDialog dialog)
    {
        dialog.Hide();
        dialog.GetParent().QueueFree();
    }

    private void ShowPreparationScenarios()
    {
        var dialog = new AcceptDialog { Title = "Сценарии и сохранённые планы", OkButtonText = "Закрыть" };
        var body = new VBoxContainer { CustomMinimumSize = new(650, 0) };
        body.AddThemeConstantOverride("separation", 12);
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 8);
        body.AddChild(grid);
        for (int i = 0; i < Presets.Length; i++)
        {
            int index = i;
            var preset = Presets[i];
            var button = Act(preset.Name, () =>
            {
                ClosePreparationDialog(dialog);
                LoadPreset(index, scenario.Map, scenario.PlayerSide);
            });
            A.Paint(button, currentSource.Preset == i ? AtlasAction.Selected : AtlasAction.Choice);
            button.Draw += () => DrawPresetIcon(button, preset.Id);
            button.Name = "Preset" + i;
            button.CustomMinimumSize = new(319, 43);
            button.TooltipText = preset.Purpose;
            grid.AddChild(button);
        }
        body.AddChild(A.Text("Мои сценарии", 15, A.Ink, true));
        var saved = Choice(savedPlans.Select(p => p.Name));
        saved.Name = "SavedPlans";
        saved.Disabled = savedPlans.Length == 0;
        if (saved.Disabled) saved.Text = "Сохранённых планов пока нет";
        body.AddChild(saved);
        if (!saved.Disabled)
        {
            saved.Select(Math.Max(0, Array.FindIndex(savedPlans, p => p.Name == currentSource.SavedName)));
            body.AddChild(Act("Открыть сохранённый план", () =>
            {
                ClosePreparationDialog(dialog);
                LoadPlan(savedPlans[saved.Selected]);
            }));
        }
        body.AddChild(Act("Вернуть черновик", () =>
        {
            ClosePreparationDialog(dialog);
            RestorePlan();
        }));
        body.AddChild(A.Text("Открытие другого плана можно отменить кнопкой «Отменить правку».", 13, A.Muted));
        A.ShowDialog(this, dialog, body);
    }

    private void ShowPreparationRoster(FieldDomain? kind, Goal? goal = null)
    {
        string team = goal?.Side ?? Side;
        var vehicles = scenario.Vehicles.Where(v => v.Side == team && (kind == null || PreparationKind(v) == kind) &&
            (goal?.Vehicles == null || goal.Vehicles.Contains(v.Vehicle))).ToArray();
        var dialog = new AcceptDialog
        {
            Name = goal == null ? "PreparationRoster" : "PreparationGoalRoster",
            Title = (goal == null ? "Команда" : PreparationGoalRosterTitle(goal)) + " · " + TeamPresentation.Name(team),
            OkButtonText = "Закрыть"
        };
        var body = new VBoxContainer { CustomMinimumSize = new(650, 0) };
        body.AddThemeConstantOverride("separation", 10);
        if (goal != null)
        {
            var purpose = A.Text(PreparationGoalRosterHint(goal), 15, A.Ink);
            purpose.Name = "GoalRosterHint";
            purpose.CustomMinimumSize = new(650, 0);
            purpose.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            body.AddChild(purpose);
        }
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new(650, 360), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true
        };
        A.StyleDetails(scroll, "Состав команды");
        var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(list);
        body.AddChild(scroll);
        if (vehicles.Length == 0) list.AddChild(A.Text("В текущем плане список пуст. Укажите машины в настройках цели.", 15, A.Rust));
        foreach (var group in vehicles.GroupBy(InReserve).OrderBy(g => g.Key))
        {
            list.AddChild(A.Text(group.Key ? $"Резерв · {group.Count()}" : $"На старте · {group.Count()}", 15, A.Ink, true));
            if (group.Key)
            {
                var explanation = A.Text("Это отдельные машины. Прибытие зависит от подготовки, пути и свободного входа.", 13, A.Muted);
                explanation.CustomMinimumSize = new(625, 0);
                explanation.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                list.AddChild(explanation);
            }
            foreach (var vehicle in group)
            {
                var build = PinnedBuild(vehicle);
                string duties = InitialDuties(vehicle).Summary;
                var button = Act("", () =>
                {
                    ClosePreparationDialog(dialog);
                    ChooseVehicle(vehicle);
                });
                A.Paint(button, vehicle.Vehicle == placementId ? AtlasAction.Selected : AtlasAction.Choice);
                button.Name = "Machine" + Array.IndexOf(scenario.Vehicles, vehicle);
                button.CustomMinimumSize = new(625, goal == null ? 82 : 104);
                button.AccessibilityName = button.TooltipText = vehicle.Vehicle + " · " + duties;
                list.AddChild(button);
                if (build != null) A.Place(button, MachinePortrait.Create(build), 8, 5, 68, 56);
                var name = A.Place(button, A.Text(vehicle.Vehicle, 17, A.Ink, true), 88, 6, goal == null ? 367 : 515, 24);
                name.ClipText = true;
                name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                if (goal == null)
                {
                    var task = A.Place(button, A.Text(PreparationGoalRole(vehicle), 12, SideColor(vehicle.Side), true), 467, 6, 136, 24);
                    task.HorizontalAlignment = HorizontalAlignment.Right;
                }
                string detail = build == null ? duties : PreparationBuildName(build) + " · " +
                    (goal == null ? duties : PreparationController(vehicle));
                var description = A.Place(button, A.Text(detail, 13, A.Muted), 88, 32, 515, goal == null ? 44 : 24);
                description.ClipText = true;
                description.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                if (goal == null)
                {
                    description.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                    description.MaxLinesVisible = 2;
                    button.AccessibilityName = button.TooltipText = vehicle.Vehicle + " · " + detail;
                }
                if (goal != null)
                {
                    var assessment = build == null ? null : PlacementAssessment.Inspect(scenario, vehicle, build, ReadyBuilds);
                    var readiness = build == null ? ("Нет выбранной сборки. Нужна правка.", A.Rust)
                        : assessment!.GoalAvailableAtStart == true
                            ? ($"На старте работает «{build.Design.Owner(assessment.GoalFunction!.Value)?.Profile.Name ?? "Устройство"}».", A.Teal)
                            : PreparationEligibility(vehicle, build, assessment);
                    var state = A.Place(button, A.Text(readiness.Item1, 13, readiness.Item2), 88, 57, 515, 42);
                    state.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                    state.MaxLinesVisible = 2;
                    state.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                    button.TooltipText += "\n" + detail + "\n" + readiness.Item1;
                }
            }
        }
        if (goal != null)
        {
            var actions = new HBoxContainer();
            actions.AddThemeConstantOverride("separation", 12);
            foreach (var item in new (string Text, Action Open)[]
            {
                ("Правила боя…", ShowPreparationGoal),
                ("Изменить список…", () => { SelectSide(team); ShowPlanDetails(0, 5); })
            })
            {
                var button = Act(item.Text, () => { ClosePreparationDialog(dialog); item.Open(); });
                button.CustomMinimumSize = new(280, 38);
                actions.AddChild(button);
            }
            body.AddChild(actions);
        }
        A.ShowDialog(this, dialog, body, "ПЛАН РАЗВЁРТЫВАНИЯ");
    }

    private void ShowPreparationActors()
    {
        showActors = true;
        ShowPlanDetails(1, actor: scenario.Actors.FirstOrDefault(a => a.Side == Side));
    }

    private void ChoosePreparationEquipment(Placement vehicle)
    {
        SelectSide(vehicle.Side!, vehicle.Vehicle);
        DrawOverview();
        planOverview.GetNode<Button>("OverviewVersion").EmitSignal(Godot.Button.SignalName.Pressed);
    }

    private (string Text, Color Color) PreparationEligibility(Placement vehicle, Build build, PlacementAssessment assessment)
    {
        if (assessment.Rejection != null) return ("Нужна правка сборки или исходного состояния.", A.Rust);
        var goal = scenario.Goals.FirstOrDefault(g => g.Side == vehicle.Side);
        if (goal?.Vehicles?.Contains(vehicle.Vehicle) == false)
            return (scenario.Contest?.Kind switch
            {
                BattleKind.Position or BattleKind.Endurance => "Эта машина не влияет на отсчёт захвата. Она поддерживает отряд.",
                BattleKind.Flag => "Эта машина не подбирает и не возвращает флаг. Она поддерживает отряд.",
                BattleKind.Elimination when vehicle.Side == scenario.EndWhen => "Не назначена получателем задачи уничтожения. Может участвовать в бою.",
                BattleKind.Elimination => "Эта машина не входит в число защищаемых целей.",
                _ => "Не входит в список машин для зачёта цели."
            }, A.Muted);
        if (EquipmentGuide.StartupConsequence(build, assessment) is { } consequence)
            return (consequence, assessment.GoalAvailableAtStart == false ? A.Rust : A.Teal);
        string part = goal == null ? "устройство" : build.Design.Owner(goal.Function)?.Profile.Name ?? goal.Function switch
        {
            FunctionKind.Payload => "орудие",
            FunctionKind.Drive => "привод",
            FunctionKind.Camera => "камера",
            FunctionKind.Radio => "радиостанция",
            FunctionKind.Controller => "контроллер",
            _ => "устройство"
        };
        if (scenario.Contest?.Kind == BattleKind.Elimination)
            return ("Машина указана в задаче стороны.", A.Muted);
        return ($"Готовность «{part}» на старте пока не оценена.", A.Muted);
    }
}
