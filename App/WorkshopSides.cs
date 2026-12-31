using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private Button submit = null!, reset = null!;
    private Action? readPlan;
    private bool pendingFields;
    private int tab, side;
    private string? person, taskId;
    private string Side => scenario.Goals[side].Side;
    private string[] People => scenario.Actors.Where(a => a.Side == Side).Select(a => a.Actor).ToArray();
    private string[] Fleet => scenario.Vehicles.Where(v => v.Side == Side).Select(v => v.Vehicle).ToArray();

    private void ShowSection()
    {
        var people = People;
        if (person == null || person != "" && !people.Contains(person)) person = people.FirstOrDefault() ?? "";
        var actor = scenario.Actors.FirstOrDefault(a => a.Actor == person);
        if (assignmentChoice is { } choice &&
            (actor == null || actor.Actor != choice.Actor || actor.Vehicle != choice.Primary || !Fleet.Contains(choice.Vehicle)))
            assignmentChoice = null;
        Button Section(string title, Action open, bool selected)
        {
            var button = Act((selected ? "✓  " : "") + title, open);
            button.Alignment = HorizontalAlignment.Left;
            button.AddThemeFontOverride("font", A.Bold);
            button.AddThemeFontSizeOverride("font_size", 15);
            A.Paint(button, selected ? AtlasAction.Selected : AtlasAction.Choice, 12);
            menu.AddChild(button);
            return button;
        }

        menu.AddChild(A.Text("СТОРОНА ДЛЯ НАСТРОЙКИ", 14, A.Muted, true));
        menu.AddChild(Navigate("Side", scenario.Goals.Select(g => TeamPresentation.Name(g.Side)), side, i =>
        {
            side = i;
            person = taskId = null;
        }));
        Section("Условия сценария", () => ShowPlanDetails(0, worldTab == 7 ? 0 : worldTab), tab == 0 && worldTab != 7);
        Section("Люди и смены", () => ShowPlanDetails(0, 7), tab == 0 && worldTab == 7);
        menu.AddChild(A.Text("КТО ПРИНИМАЕТ РЕШЕНИЯ", 14, A.Muted, true));
        menu.AddChild(Navigate("Actor", [.. people, "+ Новый актор"], actor == null ? people.Length :
            Array.IndexOf(people, person), i =>
        {
            person = i == people.Length ? "" : people[i];
            taskId = null;
            if (tab == 0 || person == "") tab = 1;
        }));
        (string Name, Action Draw)[] pages =
        [
            ("Условия сценария", Versions), ("Участники", () => Participant(actor)),
            ("Задачи", () => Tasks(actor!)), ("Тексты и сведения", () => Instructions(actor!)),
            ("Связь и данные", () => Communication(actor!)), ("Управление", () => Assignments(actor!)),
            ("Полномочия", () => Rights(actor!)), ("Программа", () => ProgramForm(actor!))
        ];
        if (actor == null && tab > 1) tab = 1;
        for (int i = 1; i < pages.Length; i++)
        {
            int page = i;
            Section(pages[i].Name, () => ShowPlanDetails(page), i == tab).Disabled = actor == null && i > 1;
        }
        if (tab != 0)
        {
            var title = A.Heading($"{pages[tab].Name}   ·   {TeamPresentation.Name(Side)}   /   {actor?.Actor ?? "Новый актор"}", 25);
            title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            form.AddChild(title);
        }
        pages[tab].Draw();
        reset.Visible = submit.Visible = readPlan != null;
    }

    private Point NewActorDestination()
    {
        var goal = scenario.Goals[side];
        if (scenario.Contest == null) return goal.Center;
        var terrain = new Terrain(scenario.Map);
        var area = scenario.UsesGoalArea(goal) ? goal : scenario.Goals.FirstOrDefault(scenario.UsesGoalArea);
        if (area != null && terrain.Contains(area.Center)) return area.Center;
        var start = scenario.Vehicles.FirstOrDefault(v => v.Side == Side && v.Mount == null && !InReserve(v) &&
            terrain.Contains(v.Start.Position));
        return start?.Start.Position ?? new Point(terrain.Width / 2, terrain.Height / 2);
    }

    private void Participant(ActorProfile? actor)
    {
        var a = actor ?? new ActorProfile(Side, "", "", NewActorDestination(), false, false, 3_000_000, false);
        var name = actor == null ? Entry("Имя и адрес", "") : null;
        var roles = Enum.GetValues<ActorRole>();
        var role = SelectField("Роль", roles.Select(Organization.RoleName), (int)a.Role);
        var division = Entry("Подразделение", a.Division);
        string[] chiefs = ["", .. People.Where(id => id != person)];
        var chief = SelectField("Руководитель", ["Без руководителя", .. chiefs.Skip(1)], Array.IndexOf(chiefs, a.Superior ?? ""));
        var human = SelectField("Исполнитель", ["Автоматика", "Человек"], a.Human ? 1 : 0);
        string[] vehicles = ["", .. Fleet];
        var primary = SelectField("Основная машина", ["Без машины", .. vehicles.Skip(1)], Array.IndexOf(vehicles, a.Vehicle));
        var plan = SelectField("План полёта", ["Без плана"], 0);
        var flights = new List<(FlightOrder Order, double Altitude)>();
        void ShowFlight(string vehicle)
        {
            var pilot = a.Vehicle == vehicle && a.Flight != null ? a :
                scenario.Actors.FirstOrDefault(x => x.Vehicle == vehicle && x.Flight != null);
            var placement = scenario.Vehicles.FirstOrDefault(v => v.Vehicle == vehicle);
            flights.Clear();
            if (pilot?.Flight is { } existing) flights.Add((existing, pilot.CruiseAltitudeM));
            foreach (var option in BasicFlights(placement))
                if (!flights.Any(f => f.Order.Launch == option.Order.Launch && f.Order.Mode == option.Order.Mode))
                    flights.Add(option);
            plan.Clear();
            plan.AddItem("Без плана");
            plan.Disabled = flights.Count == 0;
            foreach (var (order, altitude) in flights)
            {
                string launch = order.Launch switch
                {
                    LaunchAction.Vertical => "Вертикальный старт", LaunchAction.Runway => "Разбег",
                    LaunchAction.Guide => "Направляющая", LaunchAction.Release => "Отделение",
                    LaunchAction.Cancel => "Отмена старта", _ => "Без старта"
                };
                string mode = order.Mode == AirMode.Wing ? "крыло" : "зависание";
                var warning = order.Launch switch
                {
                    LaunchAction.Vertical or LaunchAction.Runway when placement?.Mount != null => "Снимите крепление",
                    LaunchAction.Guide when placement?.Mount?.Guide == null => "Нужна направляющая",
                    LaunchAction.Release when placement?.Mount == null => "Нужен носитель",
                    LaunchAction.Release when placement?.Mount?.Guide != null => "Выберите направляющую",
                    _ => null
                };
                plan.AddItem($"{launch} · {mode} · " + (warning ?? $"{order.Speed:G3} м/с · высота {altitude:G3} м"));
            }
            plan.Select(pilot != null && (vehicle != a.Vehicle || a.Flight != null) ? 1 : 0);
        }
        ShowFlight(a.Vehicle);
        primary.ItemSelected += i => ShowFlight(vehicles[i]);
        var local = SelectField("Рабочее место", ["Удалённо", "На борту основной машины"], a.Local ? 1 : 0);
        var stations = Stations(Side);
        var terminal = stations.Length == 0 ? null : SelectField("Удалённый терминал",
            ["Без терминала", .. stations.Select(t => t.Id)], Array.FindIndex(stations, t => t.Addresses?.Contains(person!) == true) + 1);
        var target = Coordinates(a.Destination);
        var fieldTarget = PayloadTarget(a, role, primary, vehicles);
        Note(scenario.Terminals.Length == 0
            ? "Автоматическая сеть связывает удалённого актора с основной машиной. Для других маршрутов настройте сеть."
            : "На борту используется терминал машины. Для удалённого актора выберите станцию со связью или оставьте его изолированным.");
        form.AddChild(Act("Настроить сеть связи", OpenNetwork));
        Note("Точка X и Y задаёт цель движения. Для взлёта выберите план полёта и отдельно назначьте управление движением. При смене машины предлагается план её пилота.");
        Note("Квалификация, место работы и отдых задаются в разделе «Люди и смены». При замене человека автоматикой его профиль удаляется.");
        if (actor != null && People.Length > 1)
        {
            var remove = Removal("Удалить актора и его связи", () => RemoveActor(a));
            remove.TooltipText = "Отменяет начальные назначения, подчинение и права этого участника. Машины остаются.";
            form.AddChild(remove);
        }
        readPlan = () =>
        {
            string id = name?.Text.Trim() ?? a.Actor;
            if (name != null)
            {
                CheckAddress(id);
                if (scenario.People.Any(p => p.Id == id))
                    throw new InvalidDataException("Имя занято сотрудником. Выберите другое имя актора.");
            }
            string vehicle = vehicles[primary.Selected];
            bool onboard = local.Selected == 1;
            if (onboard && vehicle == "") throw new InvalidDataException("Бортовому актору нужна машина.");
            var next = a with
            {
                Actor = id, Role = roles[role.Selected], Division = division.Text.Trim(), Human = human.Selected == 1,
                Superior = chief.Selected == 0 ? null : chiefs[chief.Selected], Vehicle = vehicle,
                Local = onboard, Destination = target() ?? throw new InvalidDataException("Укажите обе координаты исходной цели."),
                FieldTarget = fieldTarget(),
                Flight = plan.Selected > 0 ? flights[plan.Selected - 1].Order : null,
                CruiseAltitudeM = plan.Selected > 0 ? flights[plan.Selected - 1].Altitude : a.CruiseAltitudeM,
                CanDrive = false, CanUsePayload = false, CanManageNodes = false
            };
            if (InStaffReserve(id) && (!next.Human || next.Local))
                throw new InvalidDataException("Для смены исполнителя сначала исключите оператора из запасов.");
            Operators.Validate(next);
            var port = onboard ? scenario.Terminals.FirstOrDefault(t => t.Addresses?.Contains(vehicle) == true)
                : terminal is { Selected: > 0 } ? stations[terminal.Selected - 1] : null;
            var edited = WithActor(next) with
            {
                Terminals = AssignTerminal(id, port),
                People = scenario.People.Where(p => p.Id != id || next.Human)
                    .Select(p => p.Id == id && onboard ? p with { Vehicle = vehicle } : p).ToArray()
            };
            Organization.Validate(edited);
            RequireAdminKeys(edited);
            person = id;
            if (next.Human) staffId = id;
            UpdatePlan(edited);
        };
    }

    private Func<Transform3?> PayloadTarget(ActorProfile actor, OptionButton role, OptionButton primary, string[] vehicles)
    {
        var terrain = new Terrain(scenario.Map);
        var row = Labeled("Точка нагрузки · X, Y, Z, м", new HBoxContainer());
        LineEdit Axis(string axis, double? value)
        {
            var field = Field(value?.ToString() ?? "");
            field.Name = "Payload" + axis;
            field.PlaceholderText = axis;
            field.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            field.TextChanged += _ => MarkFields();
            row.AddChild(field);
            RegisterPlanNumber(field, $"Точка нагрузки · {axis}, м");
            return field;
        }
        var point = actor.FieldTarget;
        var x = Axis("X", point?.X);
        var y = Axis("Y", point?.Y);
        var z = Axis("Z", point?.Z);
        row.AddChild(Act("Очистить", () =>
        {
            x.Text = y.Text = z.Text = "";
            MarkFields();
        }, edit: true));

        var sites = scenario.Sites;
        var pick = Labeled("Взять центр участка", Choice(["Выберите участок…", .. sites.Select(s => s.Id)]));
        pick.Name = "PayloadSite";
        pick.ItemSelected += i =>
        {
            if (i == 0) return;
            pick.Select(0);
            var body = sites[i - 1].Body;
            if (!terrain.Contains(body.Center))
            {
                Alert("Центр участка вне карты. Проверьте «Препятствия и опасности».", true);
                return;
            }
            x.Text = body.Center.X.ToString();
            y.Text = body.Center.Y.ToString();
            z.Text = ((body.BaseZ ?? terrain.HeightAt(body.Center)) + body.Height / 2).ToString();
            MarkFields();
        };
        var hint = Text("", 15, Muted);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        form.AddChild(hint);
        void Explain()
        {
            var v = primary.Selected <= 0 ? null : scenario.Vehicles.FirstOrDefault(v => v.Vehicle == vehicles[primary.Selected]);
            var build = v == null ? null : ReadyBuilds.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version);
            var loads = build?.PayloadOptions() ?? [];
            var tools = loads.Where(p => p.Effect.Impact.WorkReachM > 0).ToArray();
            var reaches = tools.Where(p => build!.Design.Installed(p.Part)).Select(p => p.Effect.Impact.WorkReachM).Distinct().ToArray();
            bool active = actor.Program.External || (ActorRole)role.Selected is ActorRole.Operator or ActorRole.Onboard;
            pick.GetParent<Control>().Visible = active && reaches.Length > 0 && sites.Length > 0;
            hint.Text = "Z — высота от нуля карты. Пустые поля снимают точку. ";
            if (!active)
            {
                hint.Text += "Контрольная программа использует точку только у оператора и бортового актора.";
                return;
            }
            if (actor.Program.External) hint.Text += "Использование точки определяет локальная программа. ";
            else if (v == null) hint.Text += "Выберите основную машину.";
            else
            {
                hint.Text += "Для основной машины нужны телеметрия, допуск и назначение на нагрузку. ";
                if (tools.Length > 0) hint.Text += "Запрос на работу не повторяется автоматически. Подъезд задайте отдельно. «Работай X Y Z» имеет приоритет. ";
                else if (loads.Length == 0) hint.Text += "Для этой машины нагрузка не задана.";
                else if (loads is [{ Effect.Delivery.Mode: DeliveryMode.SingleUse }])
                    hint.Text += "Заданная точка разрешает одноразовое применение в пределах досягаемости. Машина выйдет из строя без возможности ремонта.";
                else if (loads is [{ Effect.Delivery.Mode: DeliveryMode.Drop }])
                    hint.Text += "Заданная точка разрешает повторные сбросы до исчерпания запаса. Груз отделяется от машины после остановки или в зависании. Координаты не задают место падения.";
                else if (loads.Any(p => p.Effect.Delivery.Mode == DeliveryMode.Timed))
                    hint.Text += "Точка служит целью обычной нагрузки. ";
                if (loads.Length > 1 && loads.Any(p => p.Effect.Delivery.Mode == DeliveryMode.SingleUse))
                    hint.Text += "Для расхода носителя нужно отдельное указание «Примени …». ";
                if (loads.Length > 1 && loads.Any(p => p.Effect.Delivery.Mode == DeliveryMode.Drop))
                    hint.Text += "Для сброса нужно отдельное указание «Сбрось …». ";
            }
            if (tools.Length == 0) return;
            if (reaches.Length == 0) hint.Text += "Установите инструмент на машину.";
            else if (sites.Length == 0) hint.Text += "Добавьте участок в разделе «Препятствия и опасности».";
            else hint.Text += $"Досягаемость до поверхности участка с учётом высоты — {string.Join(" / ", reaches)} м. " +
                "Сохраняются только координаты. Точка должна попасть внутрь свободного участка.";
        }
        Explain();
        primary.ItemSelected += _ => Explain();
        role.ItemSelected += _ => Explain();
        return () =>
        {
            if (x.Text.Trim() == "" && y.Text.Trim() == "" && z.Text.Trim() == "") return null;
            var next = new Transform3(Parse<double>(x.Text, "Точка нагрузки · X"), Parse<double>(y.Text, "Точка нагрузки · Y"),
                Parse<double>(z.Text, "Точка нагрузки · Z"), point?.Yaw ?? 0);
            if (!terrain.Contains(new(next.X, next.Y)))
                throw new InvalidDataException($"Точка нагрузки вне карты. Укажите X от 0 до {terrain.Width} м и Y от 0 до {terrain.Height} м.");
            return next;
        };
    }

    private IEnumerable<(FlightOrder Order, double Altitude)> BasicFlights(Placement? placement)
    {
        if (placement == null) yield break;
        var build = ReadyBuilds.FirstOrDefault(b => b.Id == placement.BuildId && b.Version == placement.Version);
        if (build?.Flight is not { } flight || build.Launch is not { } launch) yield break;
        double altitude = Math.Min(5, flight.CeilingM);
        if (placement.Mount is { } mount)
        {
            if (mount.Guide == null ? !launch.Release : !launch.Guide) yield break;
            var action = mount.Guide == null ? LaunchAction.Release : LaunchAction.Guide;
            if (flight.Hover is { } stationary)
                yield return (new(AirMode.Hover, Math.Min(4, stationary.Fast.Speed.Empty), 1, action), altitude);
            if (flight.Wing is { } forward)
                yield return (new(AirMode.Wing, forward.Reference.Speed.Empty, 1, action), altitude);
            yield break;
        }
        bool transition = launch.Vertical && flight.ToWing != null && flight.ToHover != null;
        if (flight.Wing is { } wing && (transition || launch.Runway != null))
            yield return (new(AirMode.Wing, wing.Reference.Speed.Empty, 1,
                transition ? LaunchAction.Vertical : LaunchAction.Runway), altitude);
        else if (launch.Vertical && flight.Hover is { } hover)
            yield return (new(AirMode.Hover, Math.Min(4, hover.Fast.Speed.Empty), 1, LaunchAction.Vertical), altitude);
    }

    private TerminalProfile[] Stations(string team) => scenario.Terminals.Where(t => t.Station?.Side == team).ToArray();

    private TerminalProfile[] AssignTerminal(string address, TerminalProfile? port) => scenario.Terminals.Select(t =>
    {
        if (t == port && t.Addresses?.Contains(address) != true)
            return t with { Addresses = [.. t.Addresses ?? [], address] };
        return t != port && t.Addresses?.Contains(address) == true
            ? t with { Addresses = t.Addresses.Where(x => x != address).ToArray() } : t;
    }).ToArray();

    private void CheckAddress(string id)
    {
        if (id == "" || scenario.Actors.Any(a => a.Actor == id) || scenario.Vehicles.Any(v => v.Vehicle == id)
            || scenario.Groups.Any(g => g.Name == id) || scenario.Boards.Any(b => b.Address == id))
            throw new InvalidDataException("Укажите свободный адрес. Имена акторов, групп, машин и сервисов должны различаться.");
    }

    private Scenario WithActor(ActorProfile next) => scenario with
    {
        Actors = person == "" ? [.. scenario.Actors, next] :
            scenario.Actors.Select(a => a.Actor == person ? next : a).ToArray()
    };

    private void RemoveActor(ActorProfile actor)
    {
        string id = actor.Actor;
        if (InStaffReserve(id)) throw new InvalidDataException("Сначала исключите оператора из запасов.");
        if (scenario.Actors.Any(a => a != actor && a.InitialTasks.Any(t => t.Author == id)))
            throw new InvalidDataException("Сначала измените автора задач, выданных этим актором.");
        if (scenario.Deliveries.FirstOrDefault(d => d.Author == id || d.Order.Recipient == id) is { } delivery)
            throw new InvalidDataException($"«Расписание поставок» · сначала измените или удалите заявку «{delivery.Order.Id}» с участием «{id}».");
        if (scenario.SupplyRoutes.FirstOrDefault(r => r.Recipient == id) is { } route)
            throw new InvalidDataException($"«Маршруты» · сначала удалите маршрут «{route.Warehouse} → {id}».");
        if (scenario.Reports.FirstOrDefault(r => r.Recipient == id) is { } report)
            throw new InvalidDataException($"«Внешнее наблюдение» · смените получателя или удалите событие для «{id}» на {Seconds(report.AtUs)} с.");
        var groups = scenario.Groups.Select(g => g with { Members = g.Members.Where(m => m != id).ToArray() })
            .Where(g => g.Members.Length != 0).ToArray();
        bool Retained(string address) => address != id &&
            !scenario.Groups.Any(g => g.Name == address && !groups.Any(x => x.Name == address));
        bool Keep(PermissionKey key) => key.Actor != id && key.Endpoint != id;
        UpdatePlan(scenario with
        {
            People = scenario.People.Where(p => p.Id != id).ToArray(),
            Actors = scenario.Actors.Where(a => a != actor).Select(a => a with
            {
                Superior = a.Superior == id ? null : a.Superior,
                Addresses = a.Addresses.Where(m => Retained(m.Address)).ToArray(),
                Briefing = a.Briefing != null && !Retained(a.Briefing.Address) ? null : a.Briefing
            }).ToArray(),
            Boards = scenario.Boards.Select(b => b with
            {
                Grants = b.Grants.Where(g => g.Actor != id).ToArray(),
                Subscriptions = b.Subscriptions.Where(g => g.Actor != id).ToArray()
            }).ToArray(),
            Groups = groups, Terminals = AssignTerminal(id, null),
            Permissions = scenario.Permissions.Where(p => Keep(p.Key)).ToArray(),
            PermissionAdmins = scenario.PermissionAdmins.Where(p => Keep(p.Key) && p.Actor != id).ToArray(),
            Functions = scenario.Functions.Select(f => f.Actor == id ? f with { Actor = null } : f).ToArray()
        });
    }

    private void Tasks(ActorProfile a)
    {
        if (InStaffReserve(a.Actor))
        {
            Note("Оператор в резерве. Поручить ему задачу можно после прибытия.");
            return;
        }
        var all = a.InitialTasks;
        var task = all.FirstOrDefault(t => t.Id == taskId) ?? (taskId == "" ? null : all.FirstOrDefault());
        form.AddChild(Navigate("Task", [.. all.Select(t => $"{t.Id}  ·  {t.Text}"), "+ Новая задача"],
            task == null ? all.Length : Array.IndexOf(all, task), i => taskId = i == all.Length ? "" : all[i].Id));
        var id = task == null ? Entry("Номер или имя задачи", "") : null;
        var authors = People;
        var author = SelectField("Источник", ["Сценарий", .. authors], Array.IndexOf(authors, task?.Author) + 1);
        PayloadAdvice(a);
        var text = Instruction(a, "Порученный результат", task?.Text ?? "", 116);
        var target = Coordinates(task?.Destination);
        Note("Точка задаётся отдельно от текста. Если она не нужна, оставьте оба поля пустыми. Номер задачи уникален у этого актора.");
        if (task != null)
        {
            bool linked = a.Directive?.TaskId == task.Id;
            form.AddChild(Removal(linked ? "Удалить задачу и связанное указание" : "Удалить задачу", () =>
            {
                taskId = null;
                UpdatePlan(WithActor(a with
                {
                    InitialTasks = all.Where(t => t != task).ToArray(),
                    Directive = linked ? null : a.Directive
                }));
            }));
        }
        readPlan = () =>
        {
            var next = new InitialTask(task?.Id ?? id!.Text.Trim(), text.Text, target(),
                author.Selected == 0 ? null : authors[author.Selected - 1]);
            var edited = WithActor(a with
            {
                InitialTasks = task == null ? [.. all, next] : all.Select(t => t == task ? next : t).ToArray()
            });
            Organization.Validate(edited);
            taskId = next.Id;
            UpdatePlan(edited);
        };
    }

    private void PayloadAdvice(ActorProfile actor)
    {
        bool assigned = scenario.Functions.Any(f => f.Actor == actor.Actor && f.Function == FunctionKind.Payload &&
            scenario.Permissions.Any(p => p.Allowed && p.Key == new PermissionKey(actor.Actor,
                PermissionKind.Candidate, f.Vehicle, FunctionKind.Payload)));
        if (ReferenceHints.PayloadAdvice(actor.Program, actor.Role, assigned) is { } advice) Note(advice);
    }

    private TextEdit Instruction(ActorProfile actor, string label, string text, int height = 82)
    {
        var editor = Paragraph(label, text, height);
        if (actor.Program == ProgramSpec.Reference)
        {
            var hint = Text("Встроенная программа · одна команда в строке или через «;».", 15, Muted);
            hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            form.AddChild(hint);
            ReferenceHints.Bind(editor, hint, new Terrain(scenario.Map));
        }
        return editor;
    }

    private void Instructions(ActorProfile a)
    {
        var info = Paragraph("Исходные сведения", a.InitialInfo);
        PayloadAdvice(a);
        var charter = Instruction(a, "Личный устав", a.Charter);
        var directive = Instruction(a, $"Исходное указание · участник «{a.Actor}»", a.Directive?.Text ?? "");
        directive.Name = "InitialDirective";
        directive.AccessibilityDescription = "Исходное указание выбранному участнику. Пустое поле снимает его.";
        var link = SelectField("К задаче", ["Без привязки", .. a.InitialTasks.Select(t => t.Id)],
            Array.FindIndex(a.InitialTasks, t => t.Id == a.Directive?.TaskId) + 1);
        var source = scenario;
        var voiceActions = Row();
        voiceActions.Name = "InitialDirectiveVoiceActions";
        var voiceReview = new VBoxContainer { Name = "InitialDirectiveVoiceReview" };
        form.AddChild(voiceReview);
        bool reviewing = false;
        async void RevealReview()
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (reviewing && GodotObject.IsInstanceValid(voiceReview) && voiceReview.IsVisibleInTree())
                body.EnsureControlVisible(voiceReview);
        }
        voiceReview.Resized += RevealReview;
        var cancelVoice = VoiceInput.Attach(voiceActions, voiceReview, directive,
            () => ReferenceEquals(source, scenario),
            () => $"Исходное указание · участник «{a.Actor}» · техника «{a.Vehicle}» · " +
                (link.Selected == 0 ? "без привязки к задаче" : $"задача «{a.InitialTasks[link.Selected - 1].Id}»"),
            normalize: a.Program == ProgramSpec.Reference ? RussianVoice.SuggestCommand : null,
            activeChanged: active =>
            {
                reviewing = active;
                submit.Disabled = active;
                body.FollowFocus = !active;
                if (active) RevealReview();
            });
        link.ItemSelected += _ => cancelVoice();
        directive.TextSet += MarkFields;
        if (a.Program == ProgramSpec.Reference)
            Note("Разделяйте команды переносом строки или знаком «;». Примеры — «Жди», «Жди задачи», «К точке 45 82».");
        readPlan = () => UpdatePlan(WithActor(a with
        {
            InitialInfo = info.Text, Charter = charter.Text,
            Directive = string.IsNullOrWhiteSpace(directive.Text) ? null :
                new(directive.Text, link.Selected == 0 ? null : a.InitialTasks[link.Selected - 1].Id)
        }));
    }
}
