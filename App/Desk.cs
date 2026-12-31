using Godot;

namespace Nrtk;

public partial class Battle
{
    private enum Page { Guide, Card, List, Messages, Marks, Event }
    private Page page;
    private readonly Button[] tabs = new Button[5];
    private RichTextLabel objective = null!;
    private RichTextLabel panel = null!;
    private OptionButton states = null!;
    private ScrollContainer scroll = null!;
    private VBoxContainer list = null!;
    private ActorView? view;
    private IReadOnlyList<(string Phrase, ReferenceSyntax Syntax)> directivePhrases = [];
    private ReferenceWait directiveWait;
    private (int Order, Command Request)? directiveRequest;
    private IReadOnlyList<Machine> machines = [];
    private VehicleRow[] roster = [];

    // A missing reading has no position or equipment status. A retained reading
    // keeps its old navigation estimate even if the source can no longer update it.
    private sealed record VehicleRow(string Vehicle, string Side, string? Operator, bool Local, Point? Destination,
        Machine? World = null, Telemetry? Sample = null, long? ReceivedUs = null, bool Access = true,
        Point? AnnouncedStart = null, bool Relayed = false)
    {
        public Point? Guidance => World?.Guidance ?? Sample?.Guidance;
        public Point? Position => World?.Pose.Position ??
            (Sample != null && PositionTime(Sample) != null ? Sample.Pose.Position : null);
        public bool Known => World != null || Sample != null;
        public bool? Drive => World?.Drive ?? Sample?.Drive;
        // A stopped, switched-off or damaged drive still reports a ground or flight mode.
        public bool Station => Drive == false && Guidance == null &&
            (World?.Ground ?? Sample?.Ground) == null && (World?.Flight ?? Sample?.Flight) == null;
        public string DriveStatus => Station ? "Станция без привода" :
            (World?.Ground ?? Sample?.Ground) == GroundOrder.Off ? "Привод выключен" :
            Drive == true ? "Привод доступен" : "Привод недоступен";
        public bool CurrentFix => Sample is { NavigationAvailable: true } sample && PositionTime(sample) == sample.SampleUs;
        public string? GroundMode => Sample?.Ground switch
        {
            GroundOrder.Go => "Режим по снимку · вперёд",
            GroundOrder.Reverse => "Режим по снимку · назад",
            GroundOrder.Stop => "Режим по снимку · стоп",
            GroundOrder.Off => "По снимку привод выключен",
            _ => null
        };
        public string? GroundCue => GroundMode is { } mode
            ? $"{mode}. Скорость не передаётся." : null;
        public bool? Camera => World?.Camera ?? Sample?.Camera;
        public bool? Payload => World?.Payload ?? Sample?.Payload;
        public bool? HasPayload => World?.HasPayload ?? Sample?.HasPayload;
        public string Energy => (World?.HasBattery ?? Sample?.HasBattery) switch
        {
            true => $"{(World?.EnergyUj ?? Sample!.EnergyUj) / 3.6e9:0.00}\u00a0Вт·ч",
            false => "Без батареи", _ => "Заряд неизвестен"
        };
        public string? Control => Station && Operator == null ? null : World == null
            ? Operator == null ? "Управление движением неизвестно" : $"Управление движением · {Operator}"
            : Operator == null ? "Нет связанного актора" : (Local ? "На борту" : "Связь") + $" · {Operator}";
        public string PlanLabel => World != null && Operator != null
            ? $"Исходный план · {Operator}" : "Исходный план";
        public string Task => Destination is { } p ? $"{PlanLabel} · {PositionText(p)}" : "Точка не задана или неизвестна";
    }

    private void ReadDesk()
    {
        var previous = view;
        view = perspectives[role] is { } actor ? episode.View(actor.Actor) : null;
        if (view?.Brief is not { Role: ActorRole.Operator or ActorRole.Onboard, Directive: { } directive } ||
            perspectives[role]!.Program != ProgramSpec.Reference)
        {
            directivePhrases = [];
            directiveWait = ReferenceWait.None;
        }
        else if (!ReferenceEquals(previous?.Brief.Directive, directive))
            directivePhrases = ReferenceProgram.Preview(directive.Text, episode.Terrain, out directiveWait);
        ReadDirectiveRequest(previous);
        if (view == null)
        {
            machines = episode.Machines;
            roster = machines.Select(machine =>
            {
                var actual = episode.AssignmentsFor(machine.Vehicle);
                var contact = actual.Drive.Actor ?? actual.Payload.Actor ?? actual.Nodes.Actor ??
                    actual.Camera.Actor ?? actual.Mechanics.Actor ??
                    episode.Scenario.Actors.FirstOrDefault(a => a.Vehicle == machine.Vehicle)?.Actor;
                var profile = episode.Scenario.Actors.FirstOrDefault(a => a.Actor == contact && a.Vehicle == machine.Vehicle);
                return new VehicleRow(machine.Vehicle, machine.Side, contact, profile?.Local == true,
                    episode.Scenario.CommandModel || actual.Drive.Actor == null ? null : profile?.Destination, machine);
            }).ToArray();
            return;
        }

        machines = [];
        var assignment = view.Assignment!;
        if (episode.Scenario.CommandModel)
        {
            view = ProjectCommandObservations(view);
            var profiles = view.TravelProfiles.ToDictionary(p => p.Vehicle);
            var sources = view.Feeds.Select(f => f.Source).Concat(profiles.Keys)
                .Concat(view.CommandReports.Where(r => r.Telemetry != null && !r.Receipts.IsDefaultOrEmpty &&
                    r.Receipts[^1].Actor == view.Actor).Select(r => r.Telemetry!.Vehicle)).Distinct();
            roster = sources.Select(vehicle =>
            {
                var state = CommandMap.State(view, vehicle);
                var feed = view.Feeds.FirstOrDefault(f => f.Source == vehicle);
                bool own = vehicle == assignment.Vehicle;
                string? driver = view.Controls.FirstOrDefault(c => c.Vehicle == vehicle && c.Function == FunctionKind.Drive)?.Actor;
                return new VehicleRow(vehicle, assignment.Side, driver, own && assignment.Local, null,
                    Sample: state?.State, ReceivedUs: state?.ReceivedUs,
                    Access: feed?.Telemetry == true || profiles.ContainsKey(vehicle) || state != null,
                    AnnouncedStart: profiles.GetValueOrDefault(vehicle)?.InitialPosition,
                    Relayed: state?.Source == "command-report");
            }).ToArray();
            return;
        }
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

    private static ActorView ProjectCommandObservations(ActorView recipient)
    {
        var streams = recipient.Streams;
        foreach (var report in recipient.CommandReports.Where(r => r.Observation != null &&
            !r.Receipts.IsDefaultOrEmpty && r.Receipts[^1].Actor == recipient.Actor))
        {
            var observation = report.Observation!;
            var previous = streams.FirstOrDefault(s => s.Slice.Source == observation.Source);
            long received = report.Receipts[^1].ReceivedUs;
            if (previous != null && previous.Slice.Sequence >= observation.Sequence) continue;
            bool newerContact = report.LastContact is { } contact &&
                (previous?.LastContact == null || contact.SampleUs >= previous.LastContact.SampleUs);
            var slice = new ReceivedSlice(observation, received, newerContact ? report.LastContact : previous?.LastContact,
                newerContact ? received : previous?.ContactReceivedUs);
            streams = previous == null ? streams.Add(slice) : streams.Replace(previous, slice);
        }
        return recipient with { Streams = streams };
    }

    private void SetupDesk()
    {
        objective = AtlasUi.Place(this, new RichTextLabel
        {
            Name = "Objective", SelectionEnabled = true, AutowrapMode = TextServer.AutowrapMode.WordSmart
        }, 758, 150, 373, 70);
        objective.AddThemeFontOverride("normal_font", AtlasUi.Body);
        objective.AddThemeFontSizeOverride("normal_font_size", 15);
        objective.AddThemeColorOverride("default_color", Ink);
        objective.AddThemeConstantOverride("line_separation", 2);
        StyleTextSelection(objective);
        string[] names = ["Сводка", "Детали", "Техника", "Сообщения", "Метки"];
        int[] widths = [68, 69, 77, 103, 61];
        int x = 742;
        for (int i = 0; i < names.Length; i++)
        {
            var tab = (Page)i;
            tabs[i] = MakeButton(names[i], x, 302, widths[i], 33, () => ShowPage(tab));
            tabs[i].Name = tab.ToString();
            tabs[i].AddThemeFontSizeOverride("font_size", 14);
            x += widths[i] + 5;
        }
        panel = new RichTextLabel
        {
            Name = "Details", Position = new(742, 345), Size = new(398, 131),
            AutowrapMode = TextServer.AutowrapMode.WordSmart, SelectionEnabled = true
        };
        panel.AddThemeFontOverride("normal_font", AtlasUi.Body);
        panel.AddThemeFontSizeOverride("normal_font_size", 15);
        panel.AddThemeConstantOverride("line_separation", 4);
        panel.AddThemeColorOverride("default_color", Ink);
        StyleTextSelection(panel);
        AddChild(panel);
        states = Selector("States", 742, _ => UpdatePage());
        states.Position = new(742, 344);
        states.Size = new(398, 34);
        Paint(states, Ink, Colors.White);
        scroll = new ScrollContainer
        {
            Name = "Fleet", Position = new(742, 384), Size = new(398, 272),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true
        };
        list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(list);
        AddChild(scroll);
    }

    private void BuildList()
    {
        states.Clear();
        foreach (string state in new[] { "Вся техника", "Нет привода или он недоступен", "Нет модуля нагрузки или он недоступен" })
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
            if (view != null) button.AddThemeFontOverride("font", AtlasUi.Body);
            button.AddThemeFontSizeOverride("font_size", 15);
            button.Pressed += () => Select(index);
            list.AddChild(button);
        }
        var empty = new Label { Text = "По этому фильтру машин нет" };
        empty.AddThemeColorOverride("font_color", Muted);
        list.AddChild(empty);
        scroll.ScrollVertical = 0;
        if (page == Page.Event) return;
        panel.Clear();
        panel.GetVScrollBar().Value = 0;
    }

    private void ShowPage(Page next)
    {
        page = next;
        if (next != Page.Guide) CancelRouteSelection();
        if (next != Page.Guide) deskExpanded = true;
        panel.Clear();
        panel.GetVScrollBar().Value = 0;
        RefreshControls();
        UpdatePage();
    }

    private void DeskControls()
    {
        LayoutBattleDesk();
        for (int i = 0; i < roster.Length; i++)
            Paint(list.GetChild<Button>(i), i == selected ? Mint : AtlasUi.Pale, Ink);
    }

    private void UpdatePage()
    {
        if (!deskExpanded && page == Page.Guide && hudPrimary != null)
        {
            RefreshHudSummary();
            return;
        }
        if (page == Page.Event) return;
        if (page == Page.List)
        {
            UpdateList();
            return;
        }
        int spacing = page == Page.Messages || page == Page.Guide &&
            (SupplyDesk || ShiftDesk || roster.Length > 0 && Selected.Sample?.Ground != null) ? 2 : 4;
        if (panel.GetThemeConstant("line_separation") != spacing)
            panel.AddThemeConstantOverride("line_separation", spacing);
        double offset = panel.GetVScrollBar().Value;
        panel.Clear();
        if (page == Page.Card && view?.Brief is { Directive: { } order, Role: ActorRole.Operator or ActorRole.Onboard } brief)
            DirectiveDetails(brief, order);
        if (page == Page.Guide) Guide();
        else if (view == null && roster.Length == 0)
            Line("На карте нет техники. Проверьте сроки поставок на складе.", Muted);
        else if (page == Page.Card && roster.Length == 0)
        {
            Line(SupplyDesk ? view!.Actor : $"{Organization.RoleName(view!.Brief.Role)}   /   {view.Actor}", Teal, true);
            Line("Нет источников телеметрии. Сообщения и задачи доступны отдельно.", Muted);
            KnownAssignments(view, null);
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

    private bool SupplyDesk => roster.Length == 0 && view is { Brief.Role: ActorRole.Supply, Objective: null };

    private KnownTask? ShownTask(ActorBrief brief) => perspectives[role]!.Program == ProgramSpec.Reference
        ? ReferenceProgram.SelectTask(brief)
        : brief.Tasks.FirstOrDefault(t => t.State == TaskState.Active);

    private void UpdateObjective()
    {
        hudObjectiveProgress = null;
        if (UpdateHudObjective()) return;
        if (view?.Objective is { Contest: not null } known)
        {
            ContestObjective(objective, known, view.Map!.DurationUs, view.Actor);
            return;
        }
        if (view == null && episode.Scenario.Contest != null)
        {
            var side = roster.Length == 0 ? episode.Scenario.Goals[0].Side : Selected.Side;
            ContestObjective(objective, episode.ResearchSide(side).Objective, episode.Scenario.DurationUs, null);
            return;
        }
        objective.TooltipText = "";
        objective.Clear();
        void Title(string title)
        {
            objective.PushFont(bold);
            objective.AddText(title + "\n");
            objective.Pop();
        }

        if (view != null)
        {
            if (view.Objective is { } target)
                Describe(target.Side, target.Function, target.Vehicles, target.EndsOnSuccess);
            else
            {
                Title(SupplyDesk ? "Снабжение   ·   «Резерв» (R)" : $"{Organization.RoleName(view.Brief.Role)}   ·   {view.Actor}");
                bool reference = perspectives[role]!.Program == ProgramSpec.Reference;
                var task = ShownTask(view.Brief);
                if (task != null)
                {
                    bool oneOfMany = !reference && view.Brief.Tasks.Any(t => t.State == TaskState.Active && t.Id != task.Id);
                    if (SupplyDesk)
                    {
                        string label = oneOfMany ? "Одна из задач" : "Задача";
                        objective.AddText($"{label} {task.Id} · ред. {task.Revision}\nПолный текст в «Деталях»");
                        objective.TooltipText = TaskDescription(task);
                        return;
                    }
                    objective.AddText(oneOfMany ? $"Одна из действующих задач · {task.Id}\n{task.Text}" :
                        TaskDescription(task, compact: reference));
                    if (reference || oneOfMany)
                        objective.TooltipText = $"Автор · {task.Author ?? "сценарий"}\nРедакция {task.Revision} от {At(task.ChangedUs)}" +
                            (oneOfMany && task.Destination is { } point ? $"\n{PositionText(point)}" : "");
                    return;
                }
                string purpose = view.Brief.InitialInfo.Split('\n', 2)[0].Trim();
                objective.AddText(purpose.Length > 0 ? purpose : "Общая цель и действующие поручения неизвестны.");
            }
            return;
        }

        var scenario = episode.Scenario;
        var goal = roster.Length == 0 ? scenario.Goals[0] : scenario.Goals.Single(g => g.Side == Selected.Side);
        Describe(goal.Side, goal.Function, goal.Vehicles ?? [], scenario.EndWhen == goal.Side);

        void Describe(string side, FunctionKind function, IReadOnlyList<string> vehicles, bool early)
        {
            string timing = early ? "успех завершит бой" : $"к концу боя ({Hours(view?.Map?.DurationUs ?? episode.Scenario.DurationUs)})";
            Title($"Цель   ·   {TeamPresentation.Name(side)}   ·   {timing}");
            string subject = vehicles.Count switch
            {
                0 => "Машина стороны", 1 => $"«{vehicles[0]}»",
                _ => "Одна из машин (" + string.Join(", ", vehicles) + ")"
            };
            string condition = function switch
            {
                FunctionKind.Drive => "привод работает",
                FunctionKind.Camera => "датчик работает",
                FunctionKind.Payload => "модуль нагрузки исправен, есть питание, управление и заряд",
                FunctionKind.Controller => "контроллер работает",
                FunctionKind.Radio => "связь доступна",
                _ => throw new InvalidOperationException()
            };
            objective.AddText($"{subject} в зоне цели, {condition}.");
        }
    }

    // A side has a publication service and ledger, not a shared actor or a live fleet.
    private void ShowSideOverview()
    {
        if (episode.PlayerSide != null) return;
        ShowSheet("Исследование   /   Обзор стороны");
        sheet!.Color = AtlasUi.Paper;
        var choice = Put(new OptionButton
        {
            Name = "ResearchSide", FitToLongestItem = false, ClipText = true
        }, 20, 89, 225, 40);
        Paint(choice, AtlasUi.Deep, AtlasUi.White);
        var selectedSide = view?.Assignment?.Side ?? (roster.Length > 0 ? Selected.Side : null);
        foreach (var goal in episode.Scenario.Goals)
        {
            choice.AddItem(TeamPresentation.Name(goal.Side));
            if (goal.Side == selectedSide) choice.Select(choice.ItemCount - 1);
        }
        CaptionAt("Только для чтения. Участники могли ещё не получить опубликованные сведения.",
            265, 83, 675, 52, Muted, 15);
        var commands = SheetButton("Команды · F4", 958, 89, 178, ShowVoiceControl);
        commands.Name = "ResearchVoiceCommands";
        commands.TooltipText = "Выбор участника, состояние машины и черновик указания голосом или с клавиатуры";

        Put(new ColorRect { Color = new("f1e5be") }, 742, 142, 398, 129);
        Put(new ColorRect { Color = AtlasUi.Gold }, 742, 142, 4, 129);
        var objective = TextBlock("SideGoal", 758, 153, 372, 109);
        var records = TextBlock("SideRecords", 742, 292, 398, 449);
        Control? map = null;
        choice.ItemSelected += _ => Render();
        Render();

        RichTextLabel TextBlock(string name, int x, int y, int width, int height)
        {
            var text = Put(new RichTextLabel
            {
                Name = name, SelectionEnabled = true, AutowrapMode = TextServer.AutowrapMode.WordSmart
            }, x, y, width, height);
            text.AddThemeFontOverride("normal_font", AtlasUi.Body);
            text.AddThemeFontSizeOverride("normal_font_size", 15);
            text.AddThemeColorOverride("default_color", Ink);
            text.AddThemeConstantOverride("line_separation", 3);
            StyleTextSelection(text);
            return text;
        }

        void Heading(RichTextLabel text, string title)
        {
            text.PushFont(bold);
            text.PushColor(Teal);
            text.AddText(title + "\n");
            text.Pop();
            text.Pop();
        }

        void Render()
        {
            var side = episode.ResearchSide(episode.Scenario.Goals[choice.Selected].Side);
            if (map != null)
            {
                sheet.RemoveChild(map);
                map.QueueFree();
            }
            map = Put(CreateSideMap(side), 20, 142, 702, 602);
            map.Name = "SideMap";
            objective.Clear();
            records.Clear();
            var goal = side.Objective;
            if (goal.Contest != null)
            {
                ContestObjective(objective, goal, side.Map.DurationUs, null);
                objective.AddText(goal.Contest.ParticipationRule is { } actualRule ? "\n" + actualRule :
                    $"\nУчастники задачи · {string.Join(", ", goal.Vehicles)}");
            }
            else
            {
                string timing = goal.EndsOnSuccess ? "успех завершит бой" : $"к концу боя ({Hours(side.Map.DurationUs)})";
                Heading(objective, $"Цель   ·   {TeamPresentation.Name(side.Side)}   ·   {timing}");
                objective.AddText($"{GoalCondition(goal.Function)}\n" +
                    $"{string.Join(", ", goal.Vehicles)}   ·   {PositionText(goal.Center)}   ·   радиус {Measure(goal.RadiusM)}\u00a0м");
            }

            Heading(records, $"Публикации   ·   {side.Marks.Length}");
            if (side.Marks.IsEmpty) records.AddText("Опубликованных отметок нет.\n");
            foreach (var mark in side.Marks.OrderByDescending(m => m.CreatedUs))
            {
                records.AddText($"{mark.Scope} / {mark.Id}   ·   в. {mark.Version}   ·   {mark.Author}\n{mark.Text}\n" +
                    $"{PositionText(mark.Position)} ±{Measure(mark.ErrorM)}\u00a0м\n" +
                    $"Замер {At(mark.ObservedUs)}   ·   опубликовано {At(mark.CreatedUs)}\n\n");
            }

            Heading(records, $"\nСкладской учёт   ·   {At(side.NowUs)}");
            if (side.Stock.Balances.IsEmpty) records.AddText("В общих записях нет данных о запасах.\n");
            foreach (var balance in side.Stock.Balances)
            {
                var item = balance.Item;
                records.AddText($"{item.Warehouse} / {item.Scope}   ·   {item.Id}\n" +
                    $"На складе {balance.Stored} {item.Unit}   ·   резерв {balance.Reserved}   ·   свободно {balance.Free}\n\n");
            }

            Heading(records, $"\nЗаявки   ·   {side.Stock.Requests.Length}");
            if (side.Stock.Requests.IsEmpty) records.AddText("В общем учёте заявок нет.\n");
            foreach (var request in side.Stock.Requests.OrderByDescending(r => r.ChangedUs))
            {
                var order = request.Order;
                var item = side.Stock.Balances.First(b => b.Item.Id == order.Item).Item;
                records.AddText($"{order.Id}   ·   {request.Author} → {order.Recipient}\n" +
                    $"{order.Item}   ·   {order.Quantity} {item.Unit}   ·   {request.StageLabel(item.Kind)}\n" +
                    $"Изменено {At(request.ChangedUs)}" + (request.Reason == null ? "" : $"   ·   {request.Reason}") + "\n\n");
            }
            objective.ScrollToLine(0);
            records.ScrollToLine(0);
        }
    }

    private static string PositionError(double meters) =>
        meters is > 0 and < .1 ? $"{meters:g3}" : Measure(meters);

    private string? GroundDistance(VehicleRow row)
    {
        // A new snapshot may still carry an older position. Never mix it with a new target.
        if (!row.Access || !row.CurrentFix || row.Sample is not
            { Ground: GroundOrder.Go or GroundOrder.Reverse, Guidance: { } target } sample ||
            Stale(sample.SampleUs)) return null;
        double distance = sample.Pose.Position.DistanceTo(target);
        if (sample.ErrorM == 0) return $"{Measure(distance)}\u00a0м";
        // Round outwards so even a small uncertainty contains the measured distance.
        double near = Math.Floor(Math.Max(0, distance - sample.ErrorM) * 10) / 10;
        double far = Math.Ceiling((distance + sample.ErrorM) * 10) / 10;
        return $"{near:0.#}–{far:0.#}\u00a0м";
    }

    private bool ShiftDesk => roster.Length == 0 && !SupplyDesk && view is { Controls.Length: > 0 } actor &&
        actor.Permissions.Any(p => p.Key.Actor == actor.Actor && p.Key.Kind == PermissionKind.ManageFunction);

    // Follow the same personal tail as the event summary, retaining at most one request.
    private sealed record Shift(int Order, long IssuedUs, long InputUs, FunctionAssignment Before,
        string? Candidate, long? Number = null, Entry? Refusal = null);
    private Shift? shift;

    private void ReadShift()
    {
        if (!ShiftDesk)
        {
            shift = null;
            return;
        }
        var events = Entries;
        int first = Math.Max(0, events.Count - PageSize * 2);
        if (shift?.Order <= first) shift = null;
        for (int i = Math.Max(first, checkedThrough); i < events.Count; i++)
        {
            var e = events[i];
            if (e is { Input: { } input, Decision.Reply.Actions: { Length: > 0 } actions } &&
                actions.FirstOrDefault(a => a.Handover != null)?.Handover is { } request)
            {
                // Handover and permission actions share the same request event.
                shift = null;
                if (actions.Count(a => a.Handover != null || a.PermissionChange != null) != 1) continue;
                var before = input.Controls.FirstOrDefault(c => c.Vehicle == request.Vehicle &&
                    c.Function == request.Function && c.Number == request.ExpectedNumber);
                if (before != null) shift = new(e.Order, e.TimeUs, input.NowUs, before, request.Candidate);
            }
            else if (shift != null && e.Kind == "control-request" && e.TimeUs == shift.IssuedUs)
                shift = shift with { Number = e.CommandId };
            else if (shift?.Number is long id && e.Kind == "control-answer" && e.CommandId == id &&
                e.Source == shift.Before.Vehicle)
                shift = shift with { Refusal = e };
        }
    }

    private void ShiftGuide(ActorView actor)
    {
        if (shift is not { Number: { } id } change ||
            actor.Controls.FirstOrDefault(c => c.Vehicle == change.Before.Vehicle &&
                c.Function == change.Before.Function) is not { } latest)
        {
            KnownAssignments(actor, null);
            return;
        }
        var old = change.Before;
        Line($"{old.Vehicle} · {FunctionTitle(old.Function)}", Ink, true);
        Line($"По данным на {At(change.InputUs)} · назначение №{old.Number} · {old.Actor ?? "не назначен"}");
        Line($"Запрос №{id} в {At(change.IssuedUs)} → {change.Candidate ?? "снять назначение"}");
        if (change.Refusal is { } response) Line($"Отказ в {At(response.TimeUs)} · {response.Detail}", Red);
        else if (latest == old)
        {
            Line("Новых сведений о назначении нет.", Muted);
            return;
        }
        Line($"Известно · назначение №{latest.Number} · {latest.Actor ?? "не назначен"}", Teal, true);
    }

    private void Guide()
    {
        if (HudGoal is { Contest: not null } goal) BattleProgress(goal);
        bool reference = !episode.Finished && view?.Brief is
            { Role: ActorRole.Operator or ActorRole.Onboard, Directive: not null } &&
            perspectives[role]!.Program == ProgramSpec.Reference;
        var hint = reference ? DirectiveHint(view!) : null;
        var shownRequest = reference && hint == null ? directiveRequest?.Request : null;
        if (roster.Length > 0)
        {
            var row = Selected;
            if (row.World != null)
                Line($"{row.Vehicle}   ·   {Channel(row).Text}", Teal, true);
            else if (row.Sample is { } sample && row.ReceivedUs is { } receipt)
            {
                bool old = Stale(sample.SampleUs);
                Line($"{row.Vehicle}   ·   замер {At(sample.SampleUs)}   ·   получен {At(receipt)}" +
                    (old ? "   ·   устарел" : ""), old ? Red : Teal, true);
            }
            else Line($"{row.Vehicle}   ·   снимок ещё не получен", Muted, true);
            if (!row.Access) Line("Нет доступа к новым снимкам", Red);
            else if (!row.Known && episode.NowUs == 0)
                Line("Запустите бой. Данные появятся после доставки первого снимка.", Muted);
            if (row.Known)
            {
                bool compact = view?.Brief is { Role: ActorRole.Operator or ActorRole.Onboard, DirectiveRevision: > 0 };
                if (row.Access || !compact || row.GroundMode == null)
                {
                    int charges = row.World?.Charges ?? row.Sample!.Charges;
                    Line($"{PayloadLine(row.HasPayload == true, row.Payload == true, charges, row.World?.Durability)}  {row.Energy}");
                }
                if (row.GroundMode is { } mode)
                {
                    if (!row.CurrentFix)
                        Line($"{mode} · " + (row.Position == null ? "позиция неизвестна" : "позиция не обновлена"), Red);
                    else if (GroundDistance(row) is { } distance) Line($"{mode} · до точки {distance}", Muted);
                    else Line(row.GroundCue!, Muted);
                }
                if (row.Sample?.LastResult is { } result)
                {
                    bool different = shownRequest is { } command &&
                        (command.Vehicle != row.Vehicle || command.Id != result.CommandId);
                    string status = compact ? CommandStatus(result, different) : CommandAnswer(row.Sample, result);
                    Line(status, result.Accepted ? Teal : Red);
                }
                else if (row.Guidance is { } point) Line($"Принятый маршрут · {PositionText(point)}");
                else Line(Functions(row));
            }
        }
        else if (!SupplyDesk && !ShiftDesk) Line(view == null ? "На карте нет машин. Проверьте резерв." : "Нет источников телеметрии.", Muted);
        bool peer = view != null && roster.Length > 0 && Selected.Vehicle != view.Assignment?.Vehicle;
        bool controls = view != null && (peer || roster.Length > 1) &&
            FunctionProfile.Kinds.Any(kind => ControlsFunction(view, Selected.Vehicle, kind));
        if (episode.Finished) Line("Нажмите «К итогам», чтобы разобрать бой.", Teal, true);
        else if (view == null && roster.Length > 0 && episode.LastFeedExpiry(Selected.Vehicle) is { } expiry)
            Line($"В {At(expiry.TimeUs)} · {expiry.Detail}", Muted);
        else if (view == null)
            Line("В «Деталях» можно сравнить состояние машины и снимок. Для указаний выберите участника.", Muted);
        else if (view.Brief.DirectiveRevision > 0)
        {
            var brief = view.Brief;
            string receipt = AnswerFor(brief) is { } decision
                ? $"последний ответ программы в {At(decision.TimeUs)}" : Receipt(brief);
            string suffix = brief.Directive == null ? " · Снято\n" : " · ";
            Line($"Указание №{brief.DirectiveRevision}{suffix}{receipt}", Teal, true);
            if (hint is { } cue) Line(cue.Text, cue.Color, cue.Strong);
            else if (shownRequest is { } request)
            {
                string target = roster.Length == 0 || request.Vehicle != Selected.Vehicle ? request.Vehicle :
                    request.Ground == GroundOrder.Stop ? "стоп" : FunctionTitle(request.Function);
                Line($"Во вводных №{brief.DirectiveRevision} · запрос №{request.Id} в {At(request.IssuedUs)} · {target}", Teal, true);
            }
            else if (brief.Directive != null) Line($"«{brief.Directive.Text}»", Teal, true);
        }
        else if (view.Brief.Charter.Revision > 1)
            Line($"Устав №{view.Brief.Charter.Revision} · {Receipt(view.Brief, true)}", Teal, true);
        else if (SupplyDesk)
        {
            SupplyGuide(view, showTask: true);
            return;
        }
        else if (ShiftDesk)
        {
            ShiftGuide(view);
            return;
        }
        else if (peer && !controls)
        {
            Line("Просмотр. Право управления не подтверждено.", Muted);
            Line(view.Controls.Any(c => c.Vehicle == Selected.Vehicle)
                ? "Известные назначения · «Детали»." : "Данные машины · «Сообщения».", Teal);
        }
        else if (!peer && view.Brief.InitialInfo.Length > 0 && view.Objective != null)
        {
            Line(perspectives.Length > 1 ? view.Brief.InitialInfo.Split('\n', 2)[0] : view.Brief.InitialInfo, Muted);
            if (perspectives.Length > 1) Line(NextRoleHint(), Teal);
        }
        else if (controls && roster.Length > 1 && perspectives[role]!.Program == ProgramSpec.Reference)
            Line("Выбор меняет только просмотр. " + (ReferenceHints.CanName(Selected.Vehicle)
                ? $"В указании задайте «Машина {Selected.Vehicle}» и действие."
                : ReferenceHints.VehicleNameWarning), Muted);
        else if (view.Brief.InitialInfo.Length > 0)
            Line(perspectives[role]!.Program.AcceptsText
                ? "Откройте «Дать указание», чтобы прочитать вводные целиком."
                : "Откройте «Вводные», чтобы прочитать сведения целиком.", Muted);
        else if (!perspectives[role]!.Program.AcceptsText)
            Line("Программа не принимает текст. Откройте вводные, чтобы изучить задачи и права.", Muted);
        else if (episode.NowUs == 0 && episode.PlayerSide != null && view.Brief.Role == ActorRole.Operator &&
            ShownTask(view.Brief) == null && perspectives.FirstOrDefault(p => p?.Role == ActorRole.Supply) is { } supplier)
        {
            string choice = perspectives.Count(p => p?.Role == ActorRole.Supply) == 1
                ? $"«{supplier.Actor}»" : "выберите снабженца";
            Line($"Снабжение · «{RoleSelector}» → {choice} → «Резерв» (R).", Teal);
        }
        else if (roster.Length > 0 && view.Controls.FirstOrDefault(c => c.Vehicle == Selected.Vehicle &&
            c.Function == FunctionKind.Payload && c.Number > 1) is { } grant)
        {
            Line($"Известно · {AssignmentText(grant.Function, grant.Number, grant.Actor)}", Muted);
            if (Selected.Sample is { HasPayload: true, Payload: false } sample &&
                sample.Devices.Count(d => d.Function == FunctionKind.Payload) == 1 &&
                sample.Devices.First(d => d.Function == FunctionKind.Payload).Problem is { } reason)
                Line($"По снимку · {reason}", Red);
        }
        else
            Line($"{Organization.RoleName(view.Brief.Role)} {view.Actor} решает, как действовать. Можно дать указание к следующему решению.", Muted);

        if (SupplyDesk) SupplyGuide(view!, showTask: false);
        else if (ShiftDesk) ShiftGuide(view!);
    }

    // Only a command attached to this actor's decision has a known input revision.
    // Standalone commands, even at the same instant, cannot be linked by time.
    private void ReadDirectiveRequest(ActorView? previous)
    {
        if (view is not { Brief: { Role: ActorRole.Operator or ActorRole.Onboard, Directive: { } directive } } actor)
        {
            directiveRequest = null;
            return;
        }
        var events = Entries;
        int first = Math.Max(0, events.Count - PageSize * 2);
        int cursor = previous == null ? 0 : checkedThrough;
        bool SameContext(ActorView input) => input.Actor == actor.Actor && input.Brief == actor.Brief &&
            input.Assignment == actor.Assignment && input.Controls.SequenceEqual(actor.Controls) &&
            input.Permissions.SequenceEqual(actor.Permissions);
        // Retain an already witnessed request as its event leaves the lookup window.
        // Fresh views/restores still reconstruct only from that bounded window.
        if (cursor == 0 || previous == null || !SameContext(previous))
            directiveRequest = null;
        for (int i = events.Count - 1; i >= Math.Max(first, cursor); i--)
        {
            if (events[i] is not { Kind: "decision", Input: { } input, Request: { } command } entry ||
                !SameContext(input) || command.Actor != actor.Actor) continue;
            directiveRequest = (entry.Order, command);
            break;
        }
    }

    private void DirectiveDetails(ActorBrief brief, ActiveDirective order)
    {
        Line($"Указание №{brief.DirectiveRevision} · {At(order.ChangedUs)} · «{order.Text}»", Ink, true);
        if (ReferenceHints.WaitLabel(directiveWait) is { } wait)
            Line($"{wait} Переход в ожидание не отменяет принятый маршрут.", Muted);
        foreach (var (phrase, syntax) in directivePhrases)
            if (syntax != ReferenceSyntax.Command)
            {
                string label = syntax switch
                {
                    ReferenceSyntax.Text => "Свободный текст без команды",
                    ReferenceSyntax.OutsideMap => "Точка вне карты",
                    _ => "Ошибка формата"
                };
                Line($"{label} · {phrase}", Red);
            }
        if (AnswerFor(brief) is { Decision.Reply: { } reply } decision)
            Line($"Ответ программы в {At(decision.TimeUs)} · {reply.Reason}");
        if (directiveRequest is not { Request: var command }) return;
        string action = command.Function == FunctionKind.Drive
            ? DriveText(command.Target, command.Ground, command.Flight) : FunctionTitle(command.Function);
        Line($"При указании №{brief.DirectiveRevision} во вводных · запрос №{command.Id} в {At(command.IssuedUs)} · {command.Vehicle} · {action}", Teal, true);
        if (roster.Length == 0 || command.Vehicle != Selected.Vehicle || Selected.Sample is not { } sample) return;
        Line(sample.LastResult is not { } result ? "В снимке нет ответа на этот запрос." :
            result.CommandId == command.Id ? "В снимке есть ответ на этот запрос." :
            $"В снимке ответ на другую команду №{result.CommandId}.", Muted);
    }

    private (string Text, Color Color, bool Strong)? DirectiveHint(ActorView actor)
    {
        var phrases = directivePhrases;
        string? wait = ReferenceHints.WaitLabel(directiveWait);
        int recognized = phrases.Count(p => p.Syntax == ReferenceSyntax.Command);
        if (phrases.Any(p => p.Syntax == ReferenceSyntax.OutsideMap))
            return ("Точка вне карты. " + (wait ?? "Текст в «Деталях»."), Red, true);
        if (phrases.Any(p => p.Syntax == ReferenceSyntax.Invalid))
            return ("Ошибка формата. " + (wait ?? "Текст в «Деталях»."), Red, true);
        if (recognized == 0)
        {
            if (roster.Length == 0 || Selected.Sample?.Ground == null || !ControlsFunction(actor, Selected.Vehicle, FunctionKind.Drive))
                return ("В тексте нет команд. См. «Детали».", Red, true);
            if (!ReferenceHints.CanName(Selected.Vehicle))
                return ("Нет команд. " + ReferenceHints.VehicleNameWarning, Red, true);
            return (roster.Length > 1 ? "Нет команд. Вставьте «Остановись» кнопкой."
                : "В тексте нет команд. Стоп — «Остановись».", Red, true);
        }
        if (recognized < phrases.Count)
            return ($"Распознано {recognized} из {phrases.Count}. " + (wait ?? "См. «Детали»."), Red, true);
        if (wait != null && directiveRequest == null)
            return ($"{wait} Движение возможно.", Muted, false);
        if (phrases.Any(p => p.Phrase.Equals("Без воздействия", StringComparison.OrdinalIgnoreCase)) &&
            AnswerFor(actor.Brief) is { Decision.Reply: { } reply })
            return (reply.Actions.Any(a => a.Command?.Function == FunctionKind.Payload)
                ? "В ответе есть запрос на нагрузку."
                : phrases.Count == 1 ? "«Без воздействия» · нет запроса на нагрузку."
                : "В ответе нет запроса на нагрузку.", Teal, true);
        return null;
    }

    private void SupplyGuide(ActorView recipient, bool showTask)
    {
        // A reply may be for a query or retry. Only the ledger reports progress.
        var stock = recipient.Stock;
        var request = stock.Requests.Where(r => r.Author == recipient.Actor).MaxBy(r => r.ChangedUs);
        var balance = request == null ? null : stock.Balances.Single(b => b.Item.Id == request.Order.Item);
        if (!recipient.Permissions.Any(p => p.Allowed && p.Key.Actor == recipient.Actor &&
            p.Key.Kind == PermissionKind.IssueStock && (balance == null ||
                p.Key.Endpoint == balance.Item.Warehouse && p.Key.Scope == balance.Item.Scope)))
            Line("Право выдачи не подтверждено.", Red);

        if (request != null && balance != null)
        {
            var order = request.Order;
            Line($"Учёт на {At(balance.ObservedUs)} · {order.Warehouse}", Muted);
            Line(request.RepairSerial is { } serial ? $"{order.Item} · ремонт {serial}" :
                $"{order.Item} · получатель {order.Recipient}");
            Line($"{request.StageLabel(balance.Item.Kind)} · {At(request.ChangedUs)}", Teal, true);
            if (request.ReturnFrom != null) Line("По отчёту машина ещё не выехала.");
        }
        if (stock.Last is { } last)
            Line(last.ReceivedUs is { } at ? $"Последний ответ в {At(at)} · {last.Answer}" :
                $"Запрос в {At(last.SentUs)} · ответ не получен", Muted);
        else if (request == null && showTask)
            Line(ShownTask(recipient.Brief)?.Text ?? "Заявки и права выдачи смотрите в разделе «Резерв» (R).");
    }

    private string RoleSelector => episode.PlayerSide == null ? "Представление" : "Чьи сведения";

    private string NextRoleHint() => $"Смена роли · «{RoleSelector}» или Page Down.";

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
        if (row.Relayed) data += " · донесение по цепочке";
        if (row.Sample == null && row.AnnouncedStart is { } start)
            data = $"Исходное размещение 00:00 · {PositionText(start)}. Текущее положение неизвестно.";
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
            string payload = row.HasPayload == null ? "" : row.HasPayload == false ? " · без модуля нагрузки" :
                row.Payload == true ? " · модуль нагрузки исправен" : " · модуль нагрузки недоступен";
            string ground = row.GroundCue is { } cue ? cue + "\n" : "";
            string control = row.Control is { } detail ? $"    ·    {detail}" : "";
            button.Text = $"{(i == selected ? "›  " : "")}{row.Vehicle}  /  {TeamPresentation.Name(row.Side)}{control}\n" +
                $"{row.Energy}{payload}\n{Functions(row)}\n{ground}{row.Task}\n{link.Text}";
        }
        list.GetChild<Label>(roster.Length).Visible = !any;
    }

    private static string Functions(VehicleRow row)
    {
        if (!row.Known) return "Состояние неизвестно";
        if (row.Sample is { } sample)
        {
            int total = 0, available = 0;
            foreach (var device in sample.Devices)
            {
                if (device.Function != FunctionKind.Camera) continue;
                total++;
                if (device.Problem == null) available++;
            }
            if (total > 1) return $"{row.DriveStatus} · Датчики · доступно {available} из {total}";
        }
        return $"{row.DriveStatus} · Датчик {(row.Camera == true ? "работает" : "недоступен")}";
    }

    private void Line(string value, Color? color = null, bool strong = false)
    {
        panel.PushColor(color ?? Ink);
        if (strong) panel.PushFont(bold);
        panel.AddText(value + "\n");
        if (strong) panel.Pop();
        panel.Pop();
    }

    private static string At(long time) => $"{time / 1e6:0.###} с";

    private static string PayloadLine(bool installed, bool available, int charges, double? durability = null)
    {
        if (!installed) return "Модуль нагрузки не установлен";
        var state = PayloadState(true, available, charges, durability);
        return $"Модуль нагрузки · {state.Title} · заряды {charges}";
    }

    private void CompareSnapshot(VehicleRow row)
    {
        // Use the same recipient as Messages, even when another actor also sees this machine.
        if (row.Operator is not { } actor)
        {
            Line("Нет связанного участника для сравнения.", Muted);
            return;
        }
        var recipient = episode.View(actor);
        Line($"{Organization.RoleName(recipient.Brief.Role)} «{actor}» · последний снимок", Teal, true);
        var source = recipient.Feeds.FirstOrDefault(f => f.Source == row.Vehicle);
        if (source == null)
        {
            Line("Машина не входит в источники участника.", Muted);
            return;
        }
        if (!source.Telemetry) Line("Нет доступа к новым снимкам", Red);
        var peer = recipient.Peers.FirstOrDefault(p => p.State.Vehicle == row.Vehicle);
        bool own = recipient.Assignment!.Vehicle == row.Vehicle;
        var sample = own ? recipient.Self : peer?.State;
        var receipt = own ? recipient.SelfReceivedUs : peer?.ReceivedUs;
        if (sample == null || receipt is not { } received)
        {
            Line("Полученных снимков нет", Muted);
            return;
        }
        long age = episode.NowUs - sample.SampleUs;
        bool old = age >= recipient.Assignment.MaxAgeUs;
        Line($"Замер {At(sample.SampleUs)} · получен {At(received)}" + (old ? " · устарел" : ""), old ? Red : Ink);
        Line($"Задержка доставки {At(received - sample.SampleUs)} · возраст замера {At(age)}", Muted);
        if (PositionTime(sample) is { } time)
        {
            if (!sample.NavigationAvailable || time != sample.SampleUs)
                Line($"Позиция не обновлена · координаты на {At(time)}", Red);
            Line($"{PositionText(sample.Pose.Position)}{HeightText(sample.AltitudeM)} ±{PositionError(sample.ErrorM)} м");
        }
        else Line("Позиция неизвестна", Muted);
        string energy = sample.HasBattery ? $"{sample.EnergyUj / 3.6e9:0.00}\u00a0Вт·ч" : "Без батареи";
        Line($"{energy} · {PayloadLine(sample.HasPayload, sample.Payload, sample.Charges)}");
        Line(sample.Guidance is { } point ? $"Маршрут · {PositionText(point)}" : "Маршрут в снимке не указан");
    }

    private void Card(VehicleRow row)
    {
        if (row.World is { } actual)
        {
            if (view != null || episode.PlayerSide != null) return;
            Line($"В бою · {row.Vehicle} · сейчас {At(episode.NowUs)}", Teal, true);
            HudMachineDetails(row);
            Line(PositionText(actual.Pose.Position) + HeightText(actual.Z), Ink, true);
            Line($"{row.Energy} · {PayloadLine(actual.HasPayload, actual.Payload, actual.Charges, actual.Durability)}");
            Line(actual.Guidance is { } route ? $"Принятый маршрут · {PositionText(route)}" : "Активного маршрута нет");
            CompareSnapshot(row);
            Line($"Связь и оборудование · {row.Vehicle}", Teal, true);
        }
        if (view != null) HudMachineDetails(row);
        var link = Channel(row);
        bool old = row.Sample != null && Stale(row.Sample.SampleUs);
        Line(link.Text, link.Interrupted || old || !row.Access ? Red : !row.Known ? Muted : Teal, true);
        if (row.Sample != null && row.ReceivedUs is { } receipt)
            Line($"Замер {At(row.Sample.SampleUs)}   ·   Получено {At(receipt)}", Muted);
        if (view != null && !row.Local && (old || row.Sample == null))
            Line("Текущее состояние канала неизвестно", Muted);
        if (view != null) KnownAssignments(view, row.Vehicle);
        if (row.Control is { } control) Line(control);
        if (row.World is { } world)
        {
            Line(row.Task);
            if (world.Flight == null)
                Line(episode.Scenario.GridPowerAvailable ? "Электросеть доступна" : "Электросеть недоступна", Muted);
        }
        else if (row.Sample is { } sample && PositionTime(sample) is { } time)
        {
            string mark = episode.Terrain.Contains(sample.Pose.Position) ? "" : "Вне карты  ·  ";
            Line($"{mark}{PositionText(sample.Pose.Position)}{HeightText(sample.AltitudeM)} ±{PositionError(sample.ErrorM)} м", Ink, true);
            if (!row.CurrentFix) Line($"Последняя позиция · {Age(time)} назад", Red);
        }
        else if (row.AnnouncedStart is { } start)
            Line($"Исходное размещение 00:00 · {PositionText(start)}. Текущее положение неизвестно.", Muted);
        else Line("Положение неизвестно", Muted);
        var cue = row.GroundCue;
        if (cue != null)
        {
            Line(cue, Muted);
            if (GroundDistance(row) is { } distance) Line($"По прямой до точки маршрута · {distance}", Teal);
        }
        if (row.Sample?.Guidance is { } target) Line($"Принятый маршрут · {PositionText(target)}", old ? Muted : Teal);
        if (row.World == null) Line(row.Task);
        if (cue != null)
        {
            Line("Приём команды не подтверждает движение. Сравнивайте расстояния до одной и той же точки.", Muted);
            if (row.Sample is { ErrorM: > 0 }) Line("Даже у стоящей машины координаты могут меняться в пределах погрешности.", Muted);
        }
        if ((row.World?.Flight ?? row.Sample?.Flight) is { } flight) Line(FlightLine(flight), Muted);
        if (row.Known)
        {
            if (row.Sample is { } snapshot)
            {
                Line(snapshot.HasBattery ? $"Заряд батарей по снимку   ·   {snapshot.EnergyUj / 3.6e9m:g5}\u00a0Вт·ч"
                    : "По снимку   ·   без батареи", Ink, true);
                Line(PayloadLine(snapshot.HasPayload, snapshot.Payload, snapshot.Charges), Ink, true);
                if (snapshot.HasPayload && !snapshot.Payload)
                    Line("Модуль может быть недоступен и при действующем назначении.", Muted);
            }
            Line(Functions(row));
            if (row.World is { HasPayload: true } armed) Line($"Прочность модуля нагрузки   {armed.Durability:0.0}", Muted);
            if (row.Sample?.LastResult is { } result)
                Line(CommandAnswer(row.Sample, result), result.Accepted ? Teal : Red);
            if (row.Sample != null)
            {
                string route = episode.PlayerSide == null ? "в представлении «Исследователь»"
                    : "в отдельном бою в роли «Исследователь»";
                Line($"Снимок не показывает ход зарядки. Состояние генераторов и остаток топлива смотрите {route} → «Узлы и диагностика».", Muted);
            }
            IEnumerable<RemoteStatus> remotes = row.World != null ? episode.Nodes(row.Vehicle) : row.Sample!.Nodes;
            int number = 0;
            foreach (var node in remotes) Line(NodeStatus(node, ++number));
            if (row.Sample is { } reading) ReceivedEquipment(reading);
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
            WorkloadHint();
            foreach (var change in episode.Preparations.Where(p => p.Request.Vehicle == row.Vehicle))
                Line($"Смена · {FunctionTitle(change.Request.Function)} → {change.Request.Candidate} · до {At(change.DueUs)}", Teal);
            Goal(row.Side);
        }
        else
        {
            if (view.Contact is { } c && c.Source == row.Vehicle) Estimate(c, view.ContactReceivedUs!.Value);
            var stream = view.Streams.FirstOrDefault(s => s.Slice.Source == row.Vehicle);
            if (stream?.LastContact is { } mark && mark != view.Contact) Estimate(mark, stream.ContactReceivedUs!.Value);
            if (row.Vehicle == view.Assignment!.Vehicle)
                Line($"Наблюдения   {view.Observations.Count}   ·   Почта   {view.Inbox.Count}   ·   Отметки   {view.Marks.Length}", Teal);
        }
    }

    private static string CommandStatus(ActionResult result, bool different = false) =>
        $"{(different ? "Другая команда" : "Команда")} №{Message.Number(result.CommandId)} · {(result.Accepted ? "принята" : "отклонена")} в {At(result.AtUs)}";

    private static string CommandAnswer(Telemetry sample, ActionResult result)
    {
        // Shorten equipment references only in the card. The journal keeps the original answer.
        string reason = result.Reason;
        if (result is { Accepted: true, Part: { } part, Load: null })
            reason = reason.Replace($" «{part}»", "").Replace($" · {part}", "");
        for (int i = 0; i < sample.Nodes.Length; i++)
            reason = reason.Replace($" {sample.Nodes[i].Part}.", $" · узел {i + 1}.");
        return $"{CommandStatus(result)} · {reason}";
    }

    private static string SensorName(string part) =>
        string.IsNullOrWhiteSpace(part) ? "Датчик" : $"Датчик «{part}»";

    private static string SensorState(DeviceStatus device)
    {
        string state = device.Enabled ? "включён" : "выключен";
        if (device.Problem == null || !device.Enabled && device.Problem == "Датчик выключен") return state;
        return $"{state} · {device.Problem}";
    }

    private void ReceivedEquipment(Telemetry sample)
    {
        foreach (var device in sample.Devices)
        {
            bool camera = device.Function == FunctionKind.Camera;
            string name = camera ? SensorName(device.Part) : $"{device.Load} · зарядов {device.Charges}";
            string state = camera ? SensorState(device) : device.Problem ??
                (device.BusyUntilUs > sample.SampleUs ? $"по снимку занято до {Seconds(device.BusyUntilUs)}" : "доступно");
            if (device.WorkReachM > 0) name += $" · вылет {Measure(device.WorkReachM)}\u00a0м";
            Line($"{name} · {state}", device.Problem == null ? Teal : Red);
        }
        foreach (var part in sample.Mechanisms)
        {
            string position = part.Joint is { } joint
                ? $" · положение {part.Offset:0.###}\u00a0{(joint.Axis == JointAxis.Yaw ? "рад" : "м")}" : "";
            string state = part.Waiting ? " · ожидает питания или управления" : part.Active switch
            {
                MechanicalAction.Move => " · перемещение",
                MechanicalAction.Place => " · установка",
                MechanicalAction.Release => " · освобождение",
                _ => ""
            };
            Line($"{part.Name}{position}{state}", part.Waiting ? Red : Ink);
        }
    }

    private void KnownAssignments(ActorView actor, string? vehicle)
    {
        bool any = false;
        foreach (var known in actor.Controls)
        {
            if (vehicle != null && known.Vehicle != vehicle) continue;
            if (!any) Line("Известные назначения", Ink, true);
            any = true;
            string machine = vehicle == null ? known.Vehicle + " · " : "";
            Line(machine + AssignmentText(known.Function, known.Number, known.Actor));
            if (known.Actor == actor.Actor && !ControlsFunction(actor, known.Vehicle, known.Function))
                Line("Право управления не подтверждено.", Red);
        }
        if (any) WorkloadHint();
    }

    private void WorkloadHint()
    {
        string route = episode.PlayerSide == null ? "в представлении" : "в отдельном бою в роли";
        Line($"Занятость людей смотрите {route} «Исследователь» → «Резерв» → «Люди».", Muted);
    }

    private static string FunctionTitle(FunctionKind kind) =>
        kind == FunctionKind.Payload ? "Модуль нагрузки" : FunctionProfile.Label(kind);

    private static string AssignmentText(FunctionKind kind, long number, string? actor) =>
        $"{FunctionTitle(kind)} · №{number} · {actor ?? "не назначен"}";

    private static string TaskDescription(KnownTask task, bool compact = false)
    {
        string title = $"Задача {task.Id} · ред. {task.Revision}";
        string point = task.Destination is { } target ? $" · {PositionText(target)}" : "";
        if (compact) return $"{title}{point}\n{task.Text}";
        string state = task.State switch { TaskState.Active => "действует", TaskState.Cancelled => "отменена", _ => "завершена" };
        return $"{title} · {task.Author ?? "сценарий"} · {state} · {task.Text}{point}";
    }

    private static string NodeStatus(RemoteStatus node, int number)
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
        return $"Узел {number} · {position} · {(node.Connected ? "подключён" : "отключён")} · {status}{action}";
    }

    private void Goal(string side)
    {
        if (episode.Finished)
        {
            foreach (var outcome in episode.Results)
                Line($"{TeamPresentation.Name(outcome.Side)}   ·   " + (outcome.Achieved ? "Цель достигнута" : $"Цель не достигнута · {outcome.Reason}"),
                    outcome.Achieved ? Teal : Red, true);
            return;
        }
        if (episode.Scenario.Contest != null)
        {
            var known = episode.ResearchSide(side).Objective;
            Line($"{TeamPresentation.Name(side)}   ·   {ContestRole(known.Contest!)}" +
                (known.Contest!.ParticipationRule == null ? $"   ·   {string.Join(", ", known.Vehicles)}" : ""), Teal, true);
            Line(ContestTask(known.Contest!));
            if (known.Contest.ParticipationRule is { } actualRule) Line(actualRule);
            if (known.Contest!.Kind is BattleKind.Position or BattleKind.Endurance) Line(GoalCondition(known.Function));
            Line(ContestStatus(known, null));
            return;
        }
        var goal = episode.Scenario.Goals.Single(g => g.Side == side);
        string requirement = goal.Function switch
        {
            FunctionKind.Drive => "рабочим приводом",
            FunctionKind.Camera => "рабочим датчиком",
            FunctionKind.Payload => "доступным модулем нагрузки",
            FunctionKind.Controller => "рабочим контроллером",
            FunctionKind.Radio => "доступной связью",
            _ => throw new InvalidOperationException()
        };
        Line($"Цель стороны «{TeamPresentation.Name(side)}»" + (goal.Vehicles == null ? "" : $"   ·   {string.Join(", ", goal.Vehicles)}"), Teal, true);
        Line($"Сохранить в зоне машину с {requirement}");
    }

    private void Estimate(Contact contact, long received, ActorView? recipient = null)
    {
        string kind = contact.Environmental ? "Среда" : "Оценка";
        Line($"{kind} · {contact.Source} · {Age(contact.SampleUs)} назад · получено {At(received)}",
            Stale(contact.SampleUs, recipient) ? Red : Muted);
        Line($"{PositionText(contact.Estimate)}{HeightText(contact.AltitudeM)} ±{Measure(contact.ErrorM)} м");
    }

    private void Messages(ActorView recipient)
    {
        string mail = recipient.Inbox.Count == 0 ? "писем нет" : $"получено {recipient.Inbox.Count}";
        Line($"Почта / {recipient.Actor} · {mail}", Teal, true);
        for (int i = recipient.Inbox.Count - 1; i >= 0; i--)
        {
            var m = recipient.Inbox[i];
            Line($"{m.Sender} → {recipient.Actor} · {Age(m.CreatedUs)} назад · получено {At(m.ReceivedUs)}", Ink, true);
            if (!string.IsNullOrEmpty(m.Text)) Line(m.Text);
            if (m.Forwarded is { } contact) Estimate(contact, m.ReceivedUs, recipient);
        }

        if (recipient.Feeds.IsEmpty)
        {
            Line("Нет источников данных машин", Muted);
            return;
        }
        if (!recipient.Streams.IsEmpty)
            Line(detailed ? "Последние пакеты. История в «Сводке»"
                : "Последние пакеты. Ещё · «Сводка» → «Все записи»", Muted);

        var focus = roster.Length == 0 ? null : recipient.Feeds.FirstOrDefault(f => f.Source == Selected.Vehicle);
        if (focus != null) ShowSource(focus);
        foreach (var feed in recipient.Feeds)
            if (feed != focus) ShowSource(feed);

        void ShowSource(Feed feed)
        {
            bool own = feed.Source == recipient.Assignment?.Vehicle;
            var peer = own ? null : recipient.Peers.FirstOrDefault(p => p.State.Vehicle == feed.Source);
            var sample = own ? recipient.Self : peer?.State;
            var receipt = own ? recipient.SelfReceivedUs : peer?.ReceivedUs;
            string title = $"Телеметрия / {feed.Source}";
            if (sample != null && receipt is { } received)
            {
                bool old = Stale(sample.SampleUs, recipient);
                Line($"{title} · Снимок получен {At(received)}" + (old ? " · устарел" : ""), old ? Red : Teal, true);
                Line($"Замер {At(sample.SampleUs)} · задержка {At(received - sample.SampleUs)}" +
                    $" · возраст {At(recipient.NowUs - sample.SampleUs)}", Muted);
            }
            else if (feed.Telemetry) Line($"{title} · Снимок ещё не получен", Muted, true);
            if (!feed.Telemetry) Line($"{feed.Source} · Нет доступа к новым снимкам", Red);

            string direction = $"{feed.Source} → {recipient.Actor}";
            var stream = recipient.Streams.FirstOrDefault(s => s.Slice.Source == feed.Source);
            if (stream == null)
            {
                Line(feed.Live ? $"{direction} · пакет наблюдений не получен"
                    : $"{direction} · нет доступа к потоку наблюдений", Muted);
                return;
            }
            var portion = stream.Slice;
            bool stale = Stale(portion.SampleUs, recipient);
            Line($"Поток / {direction} · №{portion.Sequence} · {Age(portion.SampleUs)} назад" +
                (stale ? " · устарел" : ""), stale ? Red : Teal, true);
            if (!feed.Live) Line("Нет доступа к новым данным потока", Red);
            Line($"Пакет от {At(portion.SampleUs)} · получен {At(stream.ReceivedUs)} · наблюдений {portion.Observations.Length}", Muted);
            foreach (var observation in portion.Observations) Line(Report(observation, logged: true));
            if (stream.LastContact is { } c && !portion.Observations.Any(o => o.Area == c))
            {
                Line("Оценка из более раннего пакета", Muted);
                Estimate(c, stream.ContactReceivedUs!.Value, recipient);
            }
        }
    }

    private void Marks()
    {
        if (view == null)
        {
            Line($"Публикации стороны   /   {TeamPresentation.Name(Selected.Side)}", Teal, true);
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
