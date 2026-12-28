using Godot;

namespace Nrtk;

public partial class Battle
{
    private enum Page { Card, List, Messages, Marks }
    private Page page;
    private readonly Button[] tabs = new Button[4];
    private RichTextLabel panel = null!;
    private OptionButton states = null!;
    private ScrollContainer scroll = null!;
    private VBoxContainer list = null!;
    private ActorView? view;
    private IReadOnlyList<Machine> machines = [];
    private VehicleRow[] roster = [];

    // A missing reading has no position or equipment status. A retained reading
    // keeps its old navigation estimate even if the source can no longer update it.
    private sealed record VehicleRow(string Vehicle, string Side, string? Operator, bool Local, Point? Destination,
        Machine? World = null, Telemetry? Sample = null, long? ReceivedUs = null, bool Access = true)
    {
        public Point? Guidance => World?.Guidance ?? Sample?.Guidance;
        public Point? Position => World?.Pose.Position ??
            (Sample != null && PositionTime(Sample) != null ? Sample.Pose.Position : null);
        public bool Known => World != null || Sample != null;
        public bool? Drive => World?.Drive ?? Sample?.Drive;
        public bool? Camera => World?.Camera ?? Sample?.Camera;
        public bool? Payload => World?.Payload ?? Sample?.Payload;
        public string Energy => (World?.HasBattery ?? Sample?.HasBattery) switch
        {
            true => $"{(World?.EnergyUj ?? Sample!.EnergyUj) / 3.6e9:0.00} Вт·ч",
            false => "Без батареи", _ => "Заряд неизвестен"
        };
        public string Control => World == null
            ? Operator == null ? "Управление движением неизвестно" : $"Движение · {Operator}"
            : Operator == null ? "Нет связанного актора" : (Local ? "На борту" : "Связь") + $" · {Operator}";
        public string Task => Destination is { } p ? $"Исходная точка · {PositionText(p)}" : "Точка не задана или неизвестна";
    }

    private void ReadDesk()
    {
        view = perspectives[role] is { } actor ? episode.View(actor.Actor) : null;
        if (view == null)
        {
            machines = episode.Machines;
            roster = machines.Select(machine =>
            {
                var actual = episode.AssignmentsFor(machine.Vehicle);
                var contact = actual.Drive.Actor ?? actual.Payload.Actor ?? actual.Nodes.Actor ??
                    episode.Scenario.Actors.FirstOrDefault(a => a.Vehicle == machine.Vehicle)?.Actor;
                var profile = episode.Scenario.Actors.FirstOrDefault(a => a.Actor == contact && a.Vehicle == machine.Vehicle);
                return new VehicleRow(machine.Vehicle, machine.Side, contact, profile?.Local == true,
                    actual.Drive.Actor == null ? null : profile?.Destination, machine);
            }).ToArray();
            return;
        }

        machines = [];
        var assignment = view.Assignment!;
        roster = view.Feeds.Select(source =>
        {
            bool own = source.Source == assignment.Vehicle;
            var peer = view.Peers.FirstOrDefault(p => p.State.Vehicle == source.Source);
            string? driver = view.Controls.FirstOrDefault(c => c.Vehicle == source.Source && c.Function == FunctionKind.Drive)?.Actor;
            return new VehicleRow(source.Source, assignment.Side, driver,
                own && assignment.Local, own ? assignment.Destination : null,
                Sample: own ? view.Self : peer?.State, ReceivedUs: own ? view.SelfReceivedUs : peer?.ReceivedUs,
                Access: source.Telemetry);
        }).ToArray();
    }

    private void SetupDesk()
    {
        string[] names = ["Карточка", "Техника", "Сообщения", "Отметки"];
        int[] widths = [104, 92, 116, 95];
        int x = 708;
        for (int i = 0; i < names.Length; i++)
        {
            var tab = (Page)i;
            tabs[i] = MakeButton(names[i], x, 166, widths[i], 34, () => ShowPage(tab));
            x += widths[i] + 7;
        }
        panel = new RichTextLabel
        {
            Name = "Details", Position = new(708, 214), Size = new(434, 267),
            AutowrapMode = TextServer.AutowrapMode.WordSmart, SelectionEnabled = true
        };
        panel.AddThemeFontSizeOverride("normal_font_size", 15);
        panel.AddThemeConstantOverride("line_separation", 4);
        panel.AddThemeColorOverride("default_color", Ink);
        StyleTextSelection(panel);
        AddChild(panel);
        states = Selector("States", 708, _ => UpdatePage());
        states.Position = new(708, 210);
        states.Size = new(428, 34);
        Paint(states, Ink, Colors.White);
        scroll = new ScrollContainer
        {
            Name = "Fleet", Position = new(708, 252), Size = new(434, 229),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true
        };
        list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(list);
        AddChild(scroll);
    }

    private void BuildList()
    {
        states.Clear();
        foreach (string state in new[] { "Вся техника", "Без работающего привода", "Нагрузка недоступна" })
            states.AddItem(state);
        if (view == null) states.AddItem("Нет пути в одном из направлений");
        else
        {
            states.AddItem("Снимок устарел");
            states.AddItem("Нет телеметрии");
            states.AddItem("Без доступа к новым снимкам");
        }
        foreach (var child in list.GetChildren()) child.Free();
        for (int i = 0; i < roster.Length; i++)
        {
            int index = i;
            var button = new Button
            {
                Alignment = HorizontalAlignment.Left, AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new(0, 112)
            };
            button.AddThemeFontSizeOverride("font_size", 15);
            button.Pressed += () => Select(index);
            list.AddChild(button);
        }
        var empty = new Label { Text = "По этому фильтру машин нет" };
        empty.AddThemeColorOverride("font_color", Muted);
        list.AddChild(empty);
        scroll.ScrollVertical = 0;
        panel.Clear();
    }

    private void ShowPage(Page next)
    {
        page = next;
        panel.Clear();
        RefreshControls();
        UpdatePage();
    }

    private void DeskControls()
    {
        for (int i = 0; i < tabs.Length; i++)
        {
            bool active = (Page)i == page;
            Paint(tabs[i], active ? Teal : new("e0ebe5"), active ? Colors.White : Ink);
        }
        panel.Visible = page != Page.List;
        states.Visible = scroll.Visible = page == Page.List;
        for (int i = 0; i < roster.Length; i++)
            Paint(list.GetChild<Button>(i), i == selected ? Mint : new("edf0eb"), Ink);
    }

    private void UpdatePage()
    {
        if (page == Page.List)
        {
            UpdateList();
            return;
        }
        double offset = panel.GetVScrollBar().Value;
        panel.Clear();
        if (view == null && roster.Length == 0)
            Line("На карте нет техники. Проверьте сроки поставок на складе.", Muted);
        else if (page == Page.Card && roster.Length == 0)
        {
            Line($"{Organization.RoleName(view!.Brief.Role)}   /   {view.Actor}", Teal, true);
            Line("Нет источников телеметрии. Сообщения и задачи доступны отдельно.", Muted);
            foreach (var task in view.Brief.Tasks) Line(TaskDescription(task));
        }
        else if (page == Page.Card) Card(Selected);
        else if (page == Page.Messages)
        {
            if (view != null) Messages(view);
            else if (Selected.Operator is { } driver) Messages(episode.View(driver));
            else Line("Нет связанного актора. Выберите актора в списке представлений.", Muted);
        }
        else Marks();
        panel.GetVScrollBar().Value = offset;
    }

    private (string Text, bool Interrupted) Channel(VehicleRow row)
    {
        if (row.World != null)
        {
            if (row.Operator == null) return ("Нет связанного актора", false);
            if (row.Local) return ("Бортовая связь", false);
            bool outbound = episode.Connection(row.Operator, row.Vehicle);
            bool inbound = episode.Connection(row.Vehicle, row.Operator);
            return ((outbound, inbound) switch
            {
                (true, true) => "Путь связи в обе стороны",
                (true, false) => "Путь только к машине",
                (false, true) => "Путь только от машины",
                _ => "Нет пути связи"
            }, !outbound || !inbound);
        }
        string data = row.Sample is not { } sample ? "Нет телеметрии" :
            $"Снимок №{sample.Sequence} · {Age(sample.SampleUs)} назад" + (Stale(sample.SampleUs) ? " · устарел" : "");
        return (row.Access ? data : $"{data} · нет доступа к обновлению", false);
    }

    private void UpdateList()
    {
        bool any = false;
        for (int i = 0; i < roster.Length; i++)
        {
            var row = roster[i];
            var button = list.GetChild<Button>(i);
            var link = Channel(row);
            button.Visible = states.Selected switch
            {
                1 => row.Drive == false,
                2 => row.Payload == false,
                3 => view == null ? link.Interrupted : row.Sample != null && Stale(row.Sample.SampleUs),
                4 => row.Sample == null,
                5 => !row.Access,
                _ => true
            };
            if (!button.Visible) continue;
            any = true;
            string payload = row.Payload == null ? "" : row.Payload == true ? " · нагрузка доступна" : " · нагрузка недоступна";
            button.Text = $"{(i == selected ? "›  " : "")}{row.Vehicle}  /  {row.Side}    ·    {row.Control}\n" +
                $"{row.Energy}{payload}\n{Functions(row)}\n{row.Task}\n{link.Text}";
        }
        list.GetChild<Label>(roster.Length).Visible = !any;
    }

    private static string Functions(VehicleRow row) => !row.Known ? "Состояние неизвестно" :
        $"Привод {(row.Drive == true ? "работает" : "недоступен")} · Датчик {(row.Camera == true ? "работает" : "недоступен")}";

    private void Line(string value, Color? color = null, bool strong = false)
    {
        panel.PushColor(color ?? Ink);
        if (strong) panel.PushFont(bold);
        panel.AddText(value + "\n");
        if (strong) panel.Pop();
        panel.Pop();
    }

    private static string At(long time) => $"{time / 1e6:0.###} с";

    private void Card(VehicleRow row)
    {
        var link = Channel(row);
        bool old = row.Sample != null && Stale(row.Sample.SampleUs);
        Line(link.Text, link.Interrupted || old || !row.Access ? Red : !row.Known ? Muted : Teal, true);
        if (row.Sample != null && row.ReceivedUs is { } receipt)
            Line($"Замер {At(row.Sample.SampleUs)}   ·   Получено {At(receipt)}", Muted);
        if (view != null && !row.Local && (old || row.Sample == null))
            Line("Текущее состояние канала неизвестно", Muted);
        Line($"{row.Control}   ·   {row.Task}");
        if (row.World is { } world)
        {
            Line(PositionText(world.Pose.Position) + HeightText(world.Z), Ink, true);
            if (world.Flight == null)
                Line(episode.Scenario.GridPowerAvailable ? "Электросеть доступна" : "Электросеть недоступна", Muted);
        }
        else if (row.Sample is { } sample && PositionTime(sample) is { } time)
        {
            string mark = episode.Terrain.Contains(sample.Pose.Position) ? "" : "Вне карты  ·  ";
            Line($"{mark}{PositionText(sample.Pose.Position)}{HeightText(sample.AltitudeM)} ±{Measure(sample.ErrorM)} м", Ink, true);
            if (!sample.NavigationAvailable) Line($"Последняя позиция · {Age(time)} назад", Red);
        }
        else Line("Положение неизвестно", Muted);
        if (row.Guidance is { } target) Line($"Принятый маршрут · {PositionText(target)}", old ? Muted : Teal);
        if ((row.World?.Flight ?? row.Sample?.Flight) is { } flight) Line(FlightLine(flight), Muted);
        if (row.Known)
        {
            int charges = row.World?.Charges ?? row.Sample!.Charges;
            bool installed = row.World?.HasPayload ?? row.Sample!.HasPayload;
            var state = PayloadState(installed, row.Payload == true, charges, row.World?.Durability);
            Line($"{row.Energy}    ·    Нагрузка   {state.Title}" + (installed ? $"   ·   Заряды {charges}" : ""), Ink, true);
            Line(Functions(row));
            if (row.World is { HasPayload: true } actual) Line($"Прочность нагрузки   {actual.Durability:0.0}", Muted);
            if (row.Sample?.LastResult is { } result)
                Line($"Команда {(result.Accepted ? "принята" : "отклонена")}   ·   {At(result.AtUs)}   ·   {result.Reason}");
            IEnumerable<RemoteStatus> remotes = row.World != null ? episode.Nodes(row.Vehicle) : row.Sample!.Nodes;
            foreach (var node in remotes) Line(NodeStatus(node));
        }
        else Line("Состояние оборудования неизвестно", Muted);
        if (view == null)
        {
            var assignments = episode.AssignmentsFor(row.Vehicle);
            foreach (var kind in FunctionProfile.Kinds)
            {
                var grant = assignments.For(kind);
                Line(AssignmentText(kind, grant.Number, grant.Actor));
            }
            foreach (var change in episode.Preparations.Where(p => p.Request.Vehicle == row.Vehicle))
                Line($"Смена · {FunctionProfile.Label(change.Request.Function)} → {change.Request.Candidate} · до {At(change.DueUs)}", Teal);
            Goal(row.Side);
        }
        else
        {
            foreach (var known in view.Controls.Where(c => c.Vehicle == row.Vehicle))
                Line(AssignmentText(known.Function, known.Number, known.Actor));
            if (view.Contact is { } c && c.Source == row.Vehicle) Estimate(c, view.ContactReceivedUs!.Value);
            var stream = view.Streams.FirstOrDefault(s => s.Slice.Source == row.Vehicle);
            if (stream?.LastContact is { } mark && mark != view.Contact) Estimate(mark, stream.ContactReceivedUs!.Value);
            if (row.Vehicle == view.Assignment!.Vehicle)
                Line($"Наблюдения   {view.Observations.Count}   ·   Входящие   {view.Inbox.Count}   ·   Отметки   {view.Marks.Length}", Teal);
        }
    }

    private static string AssignmentText(FunctionKind kind, long number, string? actor) =>
        $"{FunctionProfile.Label(kind)} · №{number} · {actor ?? "не назначен"}";

    private static string TaskDescription(KnownTask task)
    {
        string state = task.State switch { TaskState.Active => "действует", TaskState.Cancelled => "отменена", _ => "завершена" };
        return $"Задача {task.Id} · {task.Author ?? "сценарий"} · {state} · {task.Text}" +
            (task.Destination is { } target ? $" · {PositionText(target)}" : "");
    }

    private static string NodeStatus(RemoteStatus node)
    {
        string position = node.Stowed ? "в комплекте" : node.Selected ? "выбран" : "размещён";
        string status = node.State switch
        {
            TerminalState.Destroyed => "выведен из строя",
            TerminalState.Ready => "готов",
            _ => "недоступен"
        };
        string action = node.RemainingUs == 0 ? "" :
            $" · {(node.Stowed ? "развёртывание" : "переключение")} ещё {At(node.RemainingUs)}";
        return $"{node.Part} · {position} · {(node.Connected ? "подключён" : "отключён")} · {status}{action}";
    }

    private void Goal(string side)
    {
        if (episode.Finished)
        {
            foreach (var outcome in episode.Results)
                Line($"{outcome.Side}   ·   " + (outcome.Achieved ? "Цель достигнута" : $"Цель не достигнута · {outcome.Reason}"),
                    outcome.Achieved ? Teal : Red, true);
            return;
        }
        var goal = episode.Scenario.Goals.Single(g => g.Side == side);
        string requirement = goal.Function switch
        {
            FunctionKind.Drive => "рабочим приводом",
            FunctionKind.Camera => "рабочим датчиком",
            FunctionKind.Payload => "доступной нагрузкой",
            FunctionKind.Controller => "рабочим контроллером",
            FunctionKind.Radio => "доступной связью",
            _ => throw new InvalidOperationException()
        };
        Line($"Цель стороны «{side}»" + (goal.Vehicles == null ? "" : $"   ·   {string.Join(", ", goal.Vehicles)}"), Teal, true);
        Line($"Сохранить в зоне машину с {requirement}");
    }

    private void Estimate(Contact contact, long received)
    {
        Line($"Оценка · {contact.Source} · {Age(contact.SampleUs)} назад · получено {At(received)}",
            Stale(contact.SampleUs) ? Red : Muted);
        Line($"{PositionText(contact.Estimate)}{HeightText(contact.AltitudeM)} ±{Measure(contact.ErrorM)} м");
    }

    private void Messages(ActorView recipient)
    {
        Line($"Входящие   /   {recipient.Actor}   ·   {recipient.Inbox.Count}", Teal, true);
        for (int i = recipient.Inbox.Count - 1; i >= 0; i--)
        {
            var m = recipient.Inbox[i];
            Line($"{m.Sender}   ·   {Age(m.CreatedUs)} назад   ·   получено {At(m.ReceivedUs)}", Ink, true);
            if (!string.IsNullOrEmpty(m.Text)) Line(m.Text);
            if (m.Forwarded is { } contact) Estimate(contact, m.ReceivedUs);
        }
        if (recipient.Assignment is { Vehicle.Length: > 0 } assignment)
            Line($"Наблюдения   /   {assignment.Vehicle}   ·   {recipient.Observations.Count}", Teal, true);
        if (recipient.SelfReceivedUs is { } received) Line($"Снимок получен {At(received)}", Muted);
        foreach (var observation in recipient.Observations) Line(Report(observation));
        foreach (var stream in recipient.Streams)
        {
            var portion = stream.Slice;
            Line($"Поток   /   {portion.Source}   ·   №{portion.Sequence}   ·   {Age(portion.SampleUs)} назад",
                Stale(portion.SampleUs) ? Red : Teal, true);
            Line($"Получено {At(stream.ReceivedUs)}   ·   Наблюдений {portion.Observations.Length}", Muted);
            foreach (var observation in portion.Observations) Line(Report(observation));
            if (stream.LastContact is { } c && !portion.Observations.Any(o => o.Area == c))
                Estimate(c, stream.ContactReceivedUs!.Value);
        }
    }

    private void Marks()
    {
        if (view == null)
        {
            Line($"Публикации стороны   /   {Selected.Side}", Teal, true);
            var active = episode.Publications(Selected.Side);
            if (!active.Any()) Line("Активных отметок нет", Muted);
            foreach (var mark in active) Revision(mark);
        }
        else
        {
            Line($"Полученные отметки   /   {view.Actor}   ·   {view.Marks.Length}", Teal, true);
            foreach (var copy in view.Marks)
            {
                Revision(copy.Mark);
                Line($"Получено {At(copy.ReceivedUs)}", Muted);
            }
            foreach (var reply in view.BoardReplies)
                Line($"Ответ   ·   {reply.Scope} / {reply.Id}   ·   " +
                    (reply.Error ?? $"принята версия {reply.AppliedVersion}"), reply.Error == null ? Teal : Red);
        }

        void Revision(BoardRevision mark)
        {
            Line($"{mark.Scope} / {mark.Id}   ·   в. {mark.Version}   ·   {mark.Author}", Ink, true);
            Line(mark.Text);
            Line($"{PositionText(mark.Position)} ±{Measure(mark.ErrorM)} м   ·   {Age(mark.ObservedUs)} назад",
                Stale(mark.ObservedUs) ? Red : Muted);
        }
    }
}
