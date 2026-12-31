using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private string? placementId, conditionPart;

    private Placement? PickVehicle(bool allowNew)
    {
        var fleet = scenario.Vehicles.Where(v => v.Side == Side).ToArray();
        var current = fleet.FirstOrDefault(v => v.Vehicle == placementId) ??
            (allowNew && placementId == "" ? null : fleet.FirstOrDefault());
        var names = fleet.Select(v => v.Vehicle).ToList();
        if (allowNew) names.Add("+ Новый экземпляр");
        Labeled($"Техника · {TeamPresentation.Name(Side)}", Navigate("Placement", names,
            current == null ? fleet.Length : Array.IndexOf(fleet, current), i =>
            {
                placementId = i == fleet.Length ? "" : fleet[i].Vehicle;
                conditionPart = null;
            }));
        return current;
    }

    private void PlacementForm()
    {
        var current = PickVehicle(true);
        var terrain = new Terrain(scenario.Map);
        var row = Row();
        var map = PositionsMap(terrain, current, 418, selectVehicle: false);
        row.AddChild(map);
        var fields = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        fields.AddThemeConstantOverride("separation", 4);
        row.AddChild(fields);
        void Hint(string text)
        {
            var label = A.Text(text, 15, A.Muted);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            fields.AddChild(label);
        }

        var title = A.Heading($"{terrain.Name}  ·  {terrain.Width} × {terrain.Height} м", 22);
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        fields.AddChild(title);
        var sides = new HBoxContainer();
        fields.AddChild(sides);
        foreach (var goal in scenario.Goals)
        {
            var sideLabel = A.Text(TeamPresentation.For(goal.Side, TeamSides).Caption, 15, SideColor(goal.Side), true);
            sideLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            sideLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            sides.AddChild(sideLabel);
        }
        Hint("Квадрат — резерв." + (scenario.Goals.Any(scenario.UsesGoalArea) ? " Пунктир — зона цели." : ""));
        var legend = map.ShowFeatures(scenario);
        if (legend != "") Hint(legend);
        if (current?.Mount is { } mount)
            Hint($"✓ Носитель «{mount.Carrier}». Точка и курс действуют без крепления. Смещение — в «Старт с носителя».");
        else if (current != null)
        {
            var at = current.Start.Position;
            string location = InReserve(current) ? "Поступление из резерва" : "Старт по плану";
            Hint($"{(terrain.Contains(at) ? "✓ " : "")}{location} · X {at.X} м   Y {at.Y} м");
        }

        fields.AddChild(A.Text("Нажмите на карту или введите X и Y", 16, A.Ink, true));
        var axes = new HBoxContainer();
        axes.AddThemeConstantOverride("separation", 10);
        fields.AddChild(axes);
        LineEdit Axis(string axis, string direction, double limit, double? value)
        {
            var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            axes.AddChild(column);
            var label = $"{axis} {direction}   0–{limit} м";
            column.AddChild(A.Text(label, 15, A.Ink, true));
            var input = Field(value?.ToString() ?? "");
            input.Name = "Placement" + axis;
            input.AccessibilityName = label;
            input.PlaceholderText = axis;
            column.AddChild(input);
            RegisterPlanNumber(input, label);
            return input;
        }
        var x = Axis("X", "→", terrain.Width, current?.Start.Position.X);
        var y = Axis("Y", "↓", terrain.Height, current?.Start.Position.Y);
        var proposal = A.Text("", 14, A.Muted, true);
        proposal.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        fields.AddChild(proposal);
        EditPosition(map, terrain, current, x, y, proposal);

        LineEdit Detail(string caption, string value, bool numeric = false)
        {
            var line = new HBoxContainer();
            line.AddThemeConstantOverride("separation", 12);
            fields.AddChild(line);
            line.AddChild(A.Text(caption, 15, A.Ink, true));
            var input = Field(value);
            input.AccessibilityName = caption;
            input.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            input.TextChanged += _ => MarkFields();
            line.AddChild(input);
            input.FocusEntered += () => planNumberVoice.ClearSelection();
            if (numeric) RegisterPlanNumber(input, caption);
            return input;
        }
        var heading = Detail("Курс, рад", current?.Start.Heading.ToString() ?? "0", numeric: true);
        heading.Name = "PlacementHeading";
        ShowDirection(heading);
        Hint("0 рад — вправо. Поворот по часовой стрелке.");
        var name = current == null ? Detail("Имя экземпляра", "") : null;
        if (name != null) name.PlaceholderText = "Уникальное имя";
        Build? selectedBuild = null;
        fields.AddChild(A.Text("Сборка и версия", 15, A.Ink, true));
        var picker = BuildPicker("PlacementVersion", current, name, b => selectedBuild = b);
        fields.AddChild(picker);
        Hint(current == null ? "Имя, точка и сборка нужны для добавления машины."
            : "Заряд, урон и отказы — в «Состоянии техники».");
        var radio = current == null && scenario.Terminals.Length > 0 ? RadioConnection() : null;
        if (current != null)
            fields.AddChild(Removal("Удалить экземпляр, его назначения и связи", () => RemoveVehicle(current)));

        static double Number(LineEdit input, string label)
        {
            try { return Parse<double>(input.Text, label); }
            catch (ArgumentException) { input.GrabFocus(); throw; }
        }

        readPlan = () =>
        {
            string id = current?.Vehicle ?? name!.Text.Trim();
            if (current == null)
            {
                try { CheckAddress(id); }
                catch (InvalidDataException error)
                {
                    name!.GrabFocus();
                    throw new InvalidDataException("Введите имя экземпляра. " + error.Message, error);
                }
                if (selectedBuild == null)
                {
                    picker.GrabFocus();
                    throw new InvalidDataException("Выберите сборку в каталоге. Имя и координаты останутся в форме.");
                }
            }
            var at = new Point(Number(x, "X"), Number(y, "Y"));
            if (!terrain.Contains(at))
            {
                (at.X < 0 || at.X > terrain.Width ? x : y).GrabFocus();
                throw new InvalidDataException($"Выберите точку на карте или введите X от 0 до {terrain.Width} м и Y от 0 до {terrain.Height} м.");
            }
            var start = new Pose(at, Number(heading, "Курс, рад"));
            var vehicle = current == null ? new Placement(id, selectedBuild!.Id, selectedBuild.Version, start) { Side = Side }
                : current with { Start = start };
            var next = scenario with { Vehicles = current == null ? [.. scenario.Vehicles, vehicle] :
                scenario.Vehicles.Select(v => v == current ? vehicle : v).ToArray() };
            if (current == null)
            {
                // The compact one-machine goal continues to name only the original machine.
                next = next with { Goals = scenario.Goals.Select(g => g.Side == Side && g.Vehicles == null
                    ? g with { Vehicles = Fleet } : g).ToArray() };
                if (radio != null) next = radio(next, vehicle, selectedBuild!);
                next = next.ExplicitControl();
            }
            placementId = id;
            UpdatePlan(next);
        };
    }

    private static void ShowDirection(LineEdit heading)
    {
        var row = heading.GetParent<HBoxContainer>();
        var arrow = new Control { CustomMinimumSize = new(30, 30) };
        row.AddChild(arrow);
        var angle = A.Text("", 15, A.Teal, true);
        angle.Name = "PlacementDegrees";
        angle.CustomMinimumSize = new(62, 0);
        row.AddChild(angle);
        Vector2 direction = default;
        arrow.Draw += () =>
        {
            if (direction == Vector2.Zero) return;
            var tip = arrow.Size / 2 + direction * 12;
            var basePoint = tip - direction * 8;
            var wing = direction.Orthogonal() * 6;
            arrow.DrawLine(tip - direction * 24, tip, A.Teal, 2.5f, true);
            arrow.DrawPolyline([basePoint + wing, tip, basePoint - wing], A.Teal, 2.5f, true);
        };
        void Preview(string text)
        {
            try
            {
                // Keep radians intact. Only the preview wraps to one revolution.
                var (sin, cos) = Math.SinCos(Parse<double>(text, "Курс"));
                direction = new((float)cos, (float)sin);
                double degrees = Math.Round(360 + Math.Atan2(sin, cos) * 180 / Math.PI, 1) % 360;
                angle.Text = $"{degrees:0.#}°";
            }
            catch (ArgumentException)
            {
                direction = Vector2.Zero;
                angle.Text = "—";
            }
            arrow.QueueRedraw();
        }
        heading.TextChanged += Preview;
        Preview(heading.Text);
    }

    private void EditPosition(PositionMap map, Terrain terrain, Placement? current, LineEdit x, LineEdit y, Label proposal)
    {
        map.ProposalLabel = current?.Mount == null ? "В полях" : "Без крепления";
        void Preview()
        {
            Point? pending;
            try { pending = ReadPoint(x, y); }
            catch (ArgumentException) { pending = null; } // A number may be incomplete during typing.
            if (pending is { } p && !terrain.Contains(p)) pending = null;
            bool empty = current == null && x.Text == "" && y.Text == "";
            proposal.AddThemeColorOverride("font_color", pending == null && !empty ? A.Rust : A.Muted);
            if (pending == null)
                proposal.Text = empty ? "Новая машина появится после «Применить»." : "Укажите обе координаты в пределах карты.";
            else if (current?.Mount == null && current?.Start.Position == pending)
            {
                pending = null;
                proposal.Text = "Координаты совпадают с планом.";
            }
            else
                proposal.Text = current?.Mount == null
                    ? "Перекрестие — новая точка до «Применить»."
                    : "Перекрестие — точка без крепления.";
            map.Proposal = pending;
            map.QueueRedraw();
        }
        void Changed()
        {
            MarkFields();
            Preview();
        }

        x.TextChanged += _ => Changed();
        y.TextChanged += _ => Changed();
        map.MouseFilter = MouseFilterEnum.Stop;
        map.MouseDefaultCursorShape = CursorShape.Cross;
        map.GuiInput += e =>
        {
            if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
            var point = map.ClickPoint(click.Position);
            x.Text = point.X.ToString();
            y.Text = point.Y.ToString();
            Changed();
            map.AcceptEvent();
        };
        map.Draw += () =>
        {
            if (map.Proposal is not { } at) return;
            var center = MapPixel(terrain, map.Size, at);
            void Reticle(Color color, float width)
            {
                map.DrawArc(center, 14, 0, Mathf.Tau, 40, color, width, true);
                map.DrawLine(center - Vector2.Right * 19, center + Vector2.Right * 19, color, width, true);
                map.DrawLine(center - Vector2.Down * 19, center + Vector2.Down * 19, color, width, true);
            }
            Reticle(AtlasUi.White, 5);
            Reticle(Ink, 2);
        };
        Preview();
    }

    private void LaunchForm()
    {
        if (PickVehicle(false) is not { } craft) return;
        var builds = ReadyBuilds;
        Build? Pinned(Placement v) => builds.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version);
        bool Stored(Placement v) => scenario.Stock.Any(i => i.Kind == StockKind.Equipment && i.Id == v.Vehicle);
        var build = Pinned(craft);
        var mount = craft.Mount;
        if (mount == null && (Stored(craft) || build?.Launch is not ({ Guide: true } or { Release: true })))
        {
            Note("Выберите аппарат на карте. В F2 → «Полёт и запуск» его сборка должна допускать направляющую или отделение.");
            return;
        }

        var carriers = new List<(string Vehicle, AssemblyDesign Design, LaunchMount? Seat, string Label)>();
        foreach (var v in scenario.Vehicles)
        {
            if (v.Side != Side || v == craft || v.Mount != null || Stored(v) || Pinned(v) is not { } source) continue;
            foreach (var seat in source.Design.AirMounts(v.Vehicle))
            {
                if (scenario.Vehicles.Any(other => other != craft && other.Mount?.Carrier == v.Vehicle &&
                    other.Mount.Cradle == seat.Cradle)) continue;
                var part = source.Design.Get(seat.Cradle!);
                carriers.Add((v.Vehicle, source.Design, seat, $"{v.Vehicle} · {part.Profile.Name} ({part.Id})"));
            }
            if (source.Flight == null)
            {
                bool guideOnly = source.Design.HasLaunchCradle();
                if (!guideOnly || build?.Launch?.Guide == true && source.Design.Owner(FunctionKind.Drive) != null)
                    carriers.Add((v.Vehicle, source.Design, null, guideOnly ? $"{v.Vehicle} · Направляющая" : v.Vehicle));
            }
        }
        var kind = SelectField("Крепление", ["Без крепления", "Направляющая", "Отделение от носителя"],
            mount == null ? 0 : mount.Guide != null ? 1 : 2);
        Note("После изменения крепления выберите соответствующий «План полёта» в «Участниках». Управление движением назначается отдельно.");
        if (carriers.Count == 0)
            Note("Нужен наземный носитель или аппарат со свободным узлом отделения на карте у той же стороны.");
        int mountStart = form.GetChildCount();
        var carrier = SelectField("Носитель и узел", carriers.Select(c => c.Label),
            mount == null && carriers.Count > 0 ? 0 :
                carriers.FindIndex(c => c.Vehicle == mount?.Carrier && c.Seat?.Cradle == mount?.Cradle));
        var supply = SelectField("Питание контроллера аппарата", [], -1);
        Note("От носителя питается только контроллер. При нехватке мощности, отказе узла или отделении аппарат " +
            "переходит на свою сеть. Зарядки нет.");
        Connection[] feeds = [];
        void SupplyOptions()
        {
            supply.Clear();
            supply.AddItem("Своя сеть");
            supply.Select(0);
            if (carrier.Selected < 0 || build == null) return;
            var selected = carriers[carrier.Selected];
            var occupied = scenario.Vehicles.Where(v => v != craft && v.Mount?.Carrier == selected.Vehicle)
                .Select(v => v.Mount!.Feed).OfType<Connection>();
            feeds = [.. selected.Design.ControllerFeeds(build.Design, occupied)];
            foreach (var f in feeds)
                supply.AddItem($"{selected.Design.Get(f.From).Profile.Name} · {f.From}/{f.FromPort} → {f.To}/{f.ToPort}");
            if (mount?.Carrier == selected.Vehicle && mount.Feed is { } previous)
            {
                int index = Array.IndexOf(feeds, previous);
                supply.Select(index < 0 ? -1 : index + 1);
                if (index < 0) supply.Text = "Выберите питание заново";
            }
        }
        SupplyOptions();
        carrier.ItemSelected += _ => SupplyOptions();
        int seatStart = form.GetChildCount();
        Note("Для узла отделения выберите «Отделение от носителя». Положение и пределы задаёт крепление узла. " +
            "Для отложенного старта задайте пилоту аппарата устав «Жди». В нужный момент дайте указание «Действуй». " +
            "Разведите маршруты или высоты, чтобы избежать столкновения.");
        int offsetStart = form.GetChildCount();
        Note("Смещение от носителя. X вдоль курса, Y поперёк, Z вверх. Поворот от +X к +Y задаёт курс аппарата и направляющей.");
        Func<double> Input(string label, double value)
        {
            var field = NumericEntry(label, value.ToString());
            return () => Parse<double>(field.Text, label);
        }
        var offset = mount?.Offset ?? new(0, 0, 2);
        var x = Input("Смещение X, м", offset.X);
        var y = Input("Смещение Y, м", offset.Y);
        var z = Input("Смещение Z, м", offset.Z);
        var yaw = Input("Поворот, рад", offset.Yaw);
        var mass = Input("Предел массы, кг", mount?.MaxMassKg ?? 35);
        var size = Input("Предел габарита, м", mount?.MaxSizeM ?? 4);
        int railStart = form.GetChildCount();
        Note("Направляющие используют остаток мощности движителя носителя. Чем меньше число, тем выше приоритет. " +
            "При равном приоритете очередь определяется по имени аппарата.");
        var priority = NumericEntry("Приоритет направляющей", (mount?.Priority ?? 0).ToString());
        var run = mount?.Guide ?? new(100, 2, 1, 10);
        var length = Input("Длина пути, м", mount?.Guide == null ? 4 : mount.LengthM);
        var watts = Input("Мощность, Вт", run.Watts);
        var acceleration = Input("Ускорение, м/с²", run.Acceleration);
        var braking = Input("Торможение, м/с²", run.Deceleration);
        var limit = Input("Предел скорости, м/с", run.Limit);
        void ShowFields()
        {
            bool fixedSeat = carrier.Selected >= 0 && carriers[carrier.Selected].Seat != null;
            for (int i = mountStart; i < form.GetChildCount(); i++)
                form.GetChild<Control>(i).Visible = kind.Selected != 0 && (i < seatStart ||
                    (fixedSeat ? i < offsetStart : i >= offsetStart && (kind.Selected == 1 || i < railStart)));
        }
        ShowFields();
        kind.ItemSelected += _ => ShowFields();
        carrier.ItemSelected += _ => ShowFields();

        LaunchMount? ReadMount()
        {
            if (kind.Selected == 0) return null;
            bool guide = kind.Selected == 1;
            if (Stored(craft) || (guide ? build?.Launch?.Guide : build?.Launch?.Release) != true)
                throw new InvalidDataException("Проверьте размещение аппарата на карте и выбранный способ запуска в F2 → «Полёт и запуск».");
            if (carrier.Selected < 0) throw new InvalidDataException("Выберите носитель на карте.");
            if (supply.Selected < 0) throw new InvalidDataException("Выберите питание контроллера аппарата.");
            var feed = supply.Selected == 0 ? null : feeds[supply.Selected - 1];
            var source = carriers[carrier.Selected];
            if (source.Seat != null)
            {
                if (guide) throw new InvalidDataException("Для узла отделения выберите «Отделение от носителя».");
                return source.Seat with { Feed = feed };
            }
            if (!guide && source.Design.HasLaunchCradle())
                throw new InvalidDataException("Для отделения выберите свободный узел носителя вместо направляющей.");
            if (guide && source.Design.Owner(FunctionKind.Drive) == null)
                throw new InvalidDataException($"Для направляющей нужен движитель на «{source.Vehicle}».");
            double path = guide ? length() : 0;
            if (guide && path <= 0) throw new InvalidDataException("Длина направляющей должна быть больше нуля.");
            return new(source.Vehicle, new(x(), y(), z(), yaw()), mass(), size(),
                guide ? new(watts(), acceleration(), braking(), limit()) : null, path,
                guide ? Parse<int>(priority.Text, "Приоритет направляющей") : 0, Feed: feed);
        }
        readPlan = () =>
        {
            var next = craft with { Mount = ReadMount() };
            UpdatePlan(scenario with { Vehicles = scenario.Vehicles.Select(v => v == craft ? next : v).ToArray() });
        };
    }

    private void RemoveVehicle(Placement vehicle)
    {
        var id = vehicle.Vehicle;
        if (scenario.Goals[side].Vehicles?.Contains(id) ?? true)
            throw new InvalidDataException("Сначала выберите другие машины для цели стороны.");
        if (scenario.Actors.Any(a => a.Vehicle == id) || scenario.People.Any(p => p.Vehicle == id))
            throw new InvalidDataException("Сначала переназначьте акторов и людей этой машины.");
        if (scenario.Vehicles.Any(v => v.Mount?.Carrier == id))
            throw new InvalidDataException("Сначала уберите технику с носителя.");
        if (scenario.Stock.Any(i => i.Kind == StockKind.Equipment && i.Id == id) ||
            scenario.WorkSites.Any(s => s.Vehicle == id) || scenario.WorkOrders.Any(o => o.Vehicle == id) ||
            scenario.SupplyRoutes.Any(r => r.Recipient == id || r.Carrier?.Vehicle == id) ||
            scenario.Deliveries.Any(d => d.Order.Recipient == id))
            throw new InvalidDataException("Сначала уберите экземпляр из запаса, работ и поставок.");
        var nodes = scenario.Terminals.Where(t => t.Vehicle == id).Select(t => t.Id).ToHashSet();
        if (nodes.Count != 0 && nodes.Count == scenario.Terminals.Length)
            throw new InvalidDataException("Создайте другую станцию или терминал в «Сеть связи», чтобы не включилась автоматическая сеть.");
        if (scenario.Terminals.Any(t => nodes.Contains(t.Id) && scenario.Boards.Any(b => t.Addresses?.Contains(b.Address) == true)))
            throw new InvalidDataException("Сначала перенесите сервис на другой терминал в «Связь и данные → Общая картина».");
        var links = scenario.Links.Where(l => nodes.Contains(l.From) || nodes.Contains(l.To)).Select(l => l.Id).ToHashSet();
        if (scenario.Networks.Any(w => links.Contains(w.Link)))
            throw new InvalidDataException("Сначала снимите расписание внешней связи с каналов этой машины.");
        bool Keep(PermissionKey key) => key.Endpoint != id &&
            !(key.Kind is PermissionKind.Live or PermissionKind.Telemetry && key.Scope == id);
        placementId = null;
        UpdatePlan(scenario with
        {
            Vehicles = scenario.Vehicles.Where(v => v != vehicle).ToArray(),
            Functions = scenario.Functions.Where(f => f.Vehicle != id).ToArray(),
            Permissions = scenario.Permissions.Where(p => Keep(p.Key)).ToArray(),
            PermissionAdmins = scenario.PermissionAdmins.Where(a => Keep(a.Key)).ToArray(),
            Actors = scenario.Actors.Select(a => a with { Feeds = a.Feeds.Where(f => f.Source != id).ToArray() }).ToArray(),
            Terminals = scenario.Terminals.Where(t => t.Vehicle != id).ToArray(),
            Links = scenario.Links.Where(l => !links.Contains(l.Id)).ToArray(),
            Outages = scenario.Outages.Where(o => !links.Contains(o.Link)).ToArray()
        });
    }

    private void ConditionForm()
    {
        if (PickVehicle(false) is not { } vehicle) return;
        var build = ReadyBuilds.FirstOrDefault(b => b.Id == vehicle.BuildId && b.Version == vehicle.Version);
        if (build == null) { Note("Выберите доступную версию в «Составе и размещении»."); return; }
        var design = build.Design;
        var ids = design.Parts.Select(p => p.Id).ToArray();
        int index = Math.Max(0, Array.IndexOf(ids, conditionPart));
        string id = ids[index];
        var current = vehicle.Conditions.FirstOrDefault(c => c.Part == id);
        var part = design.Get(id).Profile;
        var power = part.Power ?? PowerProfile.Standard(part.Kind, build.Assembly);
        void Save(Placement edited) => UpdatePlan(scenario with
        {
            Vehicles = scenario.Vehicles.Select(v => v == vehicle ? edited : v).ToArray()
        });
        Note($"{Caption(build)}. Оставьте поле пустым для значения сборки. Звёздочкой отмечены изменённые части.");
        var options = build.PayloadOptions();
        if (options.Any(o => o.Effect.Delivery.Mode == DeliveryMode.Drop))
            Note("Для сброса заряжаются первые грузы на креплении. Остальные остаются на борту и сохраняют массу. Пополнить запас со склада нельзя.");
        var saved = vehicle.PayloadCharges;
        bool scalar = options.Length == 1 && saved.Length == 0 && (vehicle.Charges != null || build.Payloads.Length == 0);
        var stocks = options.Select(option =>
        {
            string name = option.Effect.Load.Name;
            int? count = scalar ? vehicle.Charges :
                saved.FirstOrDefault(s => s != null && s.Part == option.Part && s.Load == name)?.Charges;
            string label = $"{name} · {WorkshopNames.Part(design, option.Part)}";
            var input = NumericEntry(label, count?.ToString() ?? "");
            input.PlaceholderText = "По сборке";
            input.GetParent().AddChild(Text($"из {option.Charges} шт.", 15, Muted));
            input.AddThemeColorOverride("font_placeholder_color", Muted);
            return (option, input);
        }).ToArray();
        bool mismatch = vehicle.Charges != null && !scalar && !(options.Length == 0 && vehicle.Charges == 0) ||
            saved.Any(s => s == null || !options.Any(o => o.Part == s.Part && o.Effect.Load.Name == s.Load)) ||
            saved.DistinctBy(s => (s.Part, s.Load)).Count() != saved.Length;
        if (mismatch)
        {
            Note("Запасы не соответствуют этой версии сборки. Верните прежнюю версию или сбросьте запасы.");
            form.AddChild(Act("Сбросить только запасы нагрузок", () => Save(vehicle with { Charges = null, PayloadCharges = [] })));
        }
        Labeled("Часть", Navigate("ConditionPart", ids.Select(i => WorkshopNames.Part(design, i) +
            (vehicle.Conditions.Any(c => c.Part == i) ? " *" : "")), index, i => conditionPart = ids[i]));
        var durability = NumericEntry("Прочность, ед.", current?.Durability?.ToString() ?? "");
        durability.PlaceholderText = $"По сборке · {part.Resistance.Durability}";
        var outage = NumericEntry("Отказ до, с от начала", Seconds(current?.OutageUntilUs ?? 0), NumericVoiceKind.Seconds);
        var energy = part.Kind == PartKind.Battery ? NumericEntry("Заряд батареи, Дж", (current?.EnergyUj / 1_000_000m)?.ToString() ?? "") : null;
        var fuel = part.Kind == PartKind.Generator ? NumericEntry("Остаток топлива, мл", current?.FuelMl?.ToString() ?? "") : null;
        if (energy != null) energy.PlaceholderText = $"По сборке · {power.CapacityUj / 1_000_000m}";
        if (fuel != null) fuel.PlaceholderText = $"По сборке · {power.FuelMl}";
        foreach (var input in new[] { durability, energy, fuel })
            input?.AddThemeColorOverride("font_placeholder_color", Muted);
        string capacity = energy != null ? $" · заряд {power.CapacityUj / 1_000_000m} Дж" :
            fuel != null ? $" · топливо {power.FuelMl} мл" : "";
        Note($"Пределы сборки · прочность {part.Resistance.Durability}{capacity}. " +
            "Нулевая прочность означает разрушение. Временный отказ возможен при ненулевой прочности.");
        if (vehicle.Conditions.Length != 0 || vehicle.Charges != null || saved.Length > 0)
            form.AddChild(Act("Восстановить состояние всей машины по сборке", () =>
                Save(vehicle with { Conditions = [], Charges = null, PayloadCharges = [] })));
        readPlan = () =>
        {
            if (mismatch) throw new InvalidDataException("Исправьте привязку запасов к сборке.");
            var next = new List<PayloadStock>();
            int? count = vehicle.Charges;
            foreach (var (option, input) in stocks)
            {
                string name = option.Effect.Load.Name;
                int? value = string.IsNullOrWhiteSpace(input.Text) ? null : Parse<int>(input.Text, name);
                if (value < 0 || value > option.Charges)
                    throw new InvalidDataException($"«{name}», {WorkshopNames.Part(design, option.Part)}. Допустимо от 0 до {option.Charges} шт.");
                if (scalar) count = value;
                else if (value != null) next.Add(new(option.Part, name, value.Value));
            }
            var condition = new PartCondition(id,
                string.IsNullOrWhiteSpace(durability.Text) ? null : Parse<double>(durability.Text, "Прочность"),
                string.IsNullOrWhiteSpace(outage.Text) ? 0 : Micros(outage, "Отказ до"),
                string.IsNullOrWhiteSpace(energy?.Text) ? null : Parse<decimal>(energy.Text, "Заряд батареи") * 1_000_000m,
                string.IsNullOrWhiteSpace(fuel?.Text) ? null : Parse<decimal>(fuel.Text, "Остаток топлива"));
            if (condition.Durability < 0 ||
                condition.Durability > part.Resistance.Durability || condition.OutageUntilUs < 0 ||
                condition.Durability == 0 && condition.OutageUntilUs != 0 ||
                condition.EnergyUj < 0 || condition.EnergyUj > power.CapacityUj ||
                condition.FuelMl < 0 || condition.FuelMl > power.FuelMl)
                throw new InvalidDataException("Проверьте остатки и прочность в пределах от нуля до значений сборки. Разрушенной части не задают время восстановления.");
            var others = vehicle.Conditions.Where(c => c.Part != id);
            Save(vehicle with { Charges = count, PayloadCharges = [.. next], Conditions = condition == new PartCondition(id)
                ? others.ToArray() : [.. others, condition] });
        };
    }

    private void GoalForm()
    {
        var goal = scenario.Goals[side];
        var sides = scenario.Goals.Select(g => g.Side).ToArray();
        int end = Array.IndexOf(sides, scenario.EndWhen);
        var type = SelectField("Тип боя", PlanKinds.Select(p => p.Name),
            Array.FindIndex(PlanKinds, p => p.Kind == scenario.Contest?.Kind));
        type.Name = "BattleType";
        var stop = SelectField("Общее завершение", ["По времени", .. sides.Select(s => $"Досрочно по цели «{TeamPresentation.Name(s)}»")],
            scenario.Contest == null ? end + 1 : 0);
        var attacker = SelectField("Сторона атаки", sides.Select(TeamPresentation.Name), Math.Max(0, end));
        attacker.Name = "AttackSide";
        var capture = NumericEntry("Захват подряд, с", scenario.Contest is { CaptureSeconds: > 0 } rules ? rules.CaptureSeconds.ToString() : "", NumericVoiceKind.Seconds);
        capture.Name = "CaptureSeconds";
        capture.PlaceholderText = scenario.DurationUs >= 1_000_000 ? $"Целое число от 1 до {scenario.DurationUs / 1_000_000} с"
            : "Увеличьте длительность боя до 1 с или больше";
        var limit = NumericEntry("Бюджет, кр.", scenario.Budget?.Limit.ToString() ?? "");
        limit.Name = "PlanLimit";
        var cost = Text("", 15, Muted);
        cost.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        form.AddChild(cost);
        var guide = Text("", 15, Muted);
        guide.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        form.AddChild(guide);
        var center = Coordinates(goal.Center);
        var coordinates = form.GetChild<Control>(-1);
        var radius = NumericEntry("Радиус зоны, м", goal.RadiusM.ToString());
        var function = SelectField("Функция", GoalFunctions, (int)goal.Function);
        var members = Fleet.ToDictionary(id => id, id => YesNo(id, goal.Vehicles?.Contains(id) ?? true));

        BattleKind? Kind() => PlanKinds[type.Selected].Kind;
        string Defender() => sides[1 - attacker.Selected];
        void ShowRules()
        {
            var kind = Kind();
            bool attacking = attacker.Selected == side;
            stop.GetParent<Control>().Visible = kind == null;
            attacker.GetParent<Control>().Visible = kind != null;
            capture.GetParent<Control>().Visible = kind is BattleKind.Position or BattleKind.Endurance;
            coordinates.Visible = radius.GetParent<Control>().Visible = Scenario.UsesGoalArea(kind, attacking);
            function.GetParent<Control>().Visible = kind != BattleKind.Elimination;
            guide.Text = $"«{TeamPresentation.Name(Side)}» · {GoalGuide(kind, attacking, Defender())}";
            bool required = kind == BattleKind.Endurance;
            cost.Visible = limit.GetParent<Control>().Visible = required || scenario.Budget != null;
            if (!cost.Visible) return;
            string team = required ? Defender() : scenario.Budget!.Side;
            string Total(string who) => PreviewCost(() => $"{PlanQuote(scenario, who).Total} кр.");
            string total = Total(team);
            limit.PlaceholderText = required ? $"Для текущего состава нужно {total}" : "Пустое поле снимает лимит";
            cost.Text = $"Бюджет «{TeamPresentation.Name(team)}» · текущий состав и запасы — {total}. " +
                (required ? $"У атаки — {Total(sides[attacker.Selected])}. Лимит обороны можно превысить до запуска."
                    : "Лимит сохранится независимо от типа боя. Очистите поле, чтобы снять его.");
        }
        type.ItemSelected += _ => ShowRules();
        attacker.ItemSelected += _ => ShowRules();
        ShowRules();
        readPlan = () =>
        {
            var kind = Kind();
            int seconds = 0;
            if (kind is BattleKind.Position or BattleKind.Endurance)
            {
                seconds = Parse<int>(capture.Text, "Захват подряд");
                if (seconds <= 0 || seconds * 1_000_000L > scenario.DurationUs)
                    throw new InvalidDataException("Задайте положительное время захвата в пределах длительности боя.");
            }
            Budget? budget = null;
            if (kind == BattleKind.Endurance || scenario.Budget != null && !string.IsNullOrWhiteSpace(limit.Text))
            {
                long amount = Parse<long>(limit.Text, "Бюджет");
                if (amount <= 0) throw new InvalidDataException("Укажите положительный бюджет.");
                budget = new(kind == BattleKind.Endurance ? Defender() : scenario.Budget!.Side, amount);
            }
            // Keep the declared order: it breaks ties for a simultaneous flag pickup.
            var selected = (goal.Vehicles ?? []).Union(members.Keys)
                .Where(id => members.TryGetValue(id, out var field) && field.Selected == 1).ToArray();
            if (selected.Length == 0) throw new InvalidDataException("Выберите хотя бы одну машину стороны.");
            var next = goal with { Vehicles = selected };
            if (kind != BattleKind.Elimination) next = next with { Function = (FunctionKind)function.Selected };
            if (Scenario.UsesGoalArea(kind, attacker.Selected == side))
            {
                var meters = Parse<double>(radius.Text, "Радиус зоны");
                if (center() is not { } point || !new Terrain(scenario.Map).Contains(point) || meters <= 0)
                    throw new InvalidDataException("Укажите центр в пределах карты и положительный радиус.");
                next = next with { Center = point, RadiusM = meters };
            }
            UpdatePlan(scenario with
            {
                Contest = kind is { } battle ? new(battle, seconds) : null,
                EndWhen = kind != null ? sides[attacker.Selected] : stop.Selected == 0 ? null : sides[stop.Selected - 1],
                Budget = budget,
                Goals = scenario.Goals.Select(g => g == goal ? next : g).ToArray()
            });
        };
    }
}
