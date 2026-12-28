using Godot;

namespace Nrtk;

public partial class Battle
{
    private static string Seconds(long us) => $"{us / 1e6:0.######} с";
    private static string Hours(long us) => us < 3_600_000_000 ? Seconds(us) : $"{us / 3.6e9:0.###} ч";
    private static string Device(FunctionKind f) => f switch
    {
        FunctionKind.Drive => "Движение", FunctionKind.Camera => "Камера",
        FunctionKind.Controller => "Контроллер", FunctionKind.Payload => "Нагрузка", _ => "Связь"
    };

    private void ShowResults()
    {
        if (!episode.Finished) return;
        var actor = perspectives[role];
        ShowSheet(actor == null ? "Итоги   /   Исследователь" : $"Итоги   /   {actor.Side}   ·   {actor.Actor}");
        sheet!.Color = AtlasUi.Paper;
        ResultActions();
        var map = Put(CreateResultMap(), 24, 155, 535, 503);
        var text = Put(new RichTextLabel
        {
            Name = "OutcomeText", SelectionEnabled = true, FocusMode = FocusModeEnum.All,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        }, 28, 163, 1100, 572);
        text.AddThemeFontOverride("normal_font", AtlasUi.Body);
        text.AddThemeFontSizeOverride("normal_font_size", 16);
        text.AddThemeColorOverride("default_color", Ink);
        text.AddThemeColorOverride("font_selected_color", Colors.White);
        text.AddThemeConstantOverride("line_separation", 3);

        void Line(string value) => text.AddText(value + "\n");
        void Title(string value)
        {
            text.PushColor(Teal);
            text.PushFont(bold);
            Line(value);
            text.Pop();
            text.Pop();
        }
        void Outcome(Outcome result)
        {
            Title($"{result.Side}   /   " + (result.Achieved ? "Цель достигнута" : "Цель не достигнута"));
            Line(result.Reason);
        }
        if (actor != null)
        {
            ShowActorResult(episode.ActorResult(actor.Actor), actor, text);
            return;
        }

        var report = episode.ResearchResults();
        var scenario = episode.Scenario;
        var ledger = episode.Inventory;
        var trips = episode.Trips.ToDictionary(t => t.Key);
        var jobs = episode.Jobs;
        var people = episode.People;
        void Goals()
        {
            if (scenario.Contest is { } contest)
            {
                foreach (var outcome in episode.Results)
                {
                    string roleName = outcome.Side == scenario.EndWhen ? "Атака" : "Оборона";
                    Title($"{roleName}   ·   {outcome.Side}   ·   {(outcome.Achieved ? "Победа" : "Поражение")}");
                }
                ContestFacts(contest.Kind, episode.Results[0].Reason, scenario.DurationUs, Title, Line);
                Title("\nЧто проверить в следующем бою");
                Line(ContestRetry(contest.Kind));
                return;
            }
            Title($"{episode.Terrain.Name}   ·   {Seconds(episode.NowUs)}" +
                (episode.EndedEarly ? "   ·   досрочное завершение" : "   ·   конец боя"));
            foreach (var goal in scenario.Goals)
            {
                var outcome = episode.Results.Single(r => r.Side == goal.Side);
                Title($"\n{goal.Side}   ·   " + (outcome.Achieved ? "Цель достигнута" : "Цель не достигнута"));
                Line(GoalCondition(goal.Function));
                var candidates = report.Candidates.Where(c => c.Side == goal.Side).ToArray();
                foreach (var c in candidates)
                {
                    string position = !c.Present ? "вне карты" : !c.InArea ? "вне зоны" :
                        $"в зоне · {c.Problem ?? "функция доступна"}";
                    Line($"{c.Vehicle}   ·   {position}");
                }
                string trial = candidates.All(c => !c.Present)
                    ? "Сравните время ввода машины из резерва со сроком цели."
                    : Experiment(goal.Function, outcome.Achieved, candidates.All(c => !c.InArea),
                        candidates.Any(c => c.InArea && c.Problem == "Заряды закончились"));
                Line("Для сравнения   ·   " + trial);
            }
        }
        void Summary()
        {
            string end = episode.EndedEarly ? $"Досрочно по цели стороны «{scenario.EndWhen}»" : "Истекло заданное время";
            Title($"{episode.Terrain.Name}   ·   {Seconds(episode.NowUs)} из {Seconds(scenario.DurationUs)}   ·   {end}");
            Line($"{episode.RunDescription}   ·   событий {episode.Events.Count}\n");
            foreach (var s in report.Sides)
            {
                Outcome(episode.Results.Single(r => r.Side == s.Side));
                var goal = scenario.Goals.Single(g => g.Side == s.Side);
                if (scenario.Contest == null)
                    Line($"В зоне {PositionText(goal.Center)}, радиус {goal.RadiusM} м   ·   {Device(goal.Function)}   ·   " +
                        (goal.Vehicles == null ? "любая машина стороны" : string.Join(", ", goal.Vehicles)));
                else
                {
                    var known = episode.ResearchSide(goal.Side).Objective;
                    Line($"{ContestRole(known.Contest!)}   ·   участники задачи   ·   {string.Join(", ", known.Vehicles)}");
                }
                Line($"Игровые потери на карте · {s.OnMapLosses} чел.     Машин с разрушенной основой · {s.Destroyed}");
                Line($"Работа на карте · {Hours(s.OnMapWorkUs)}     Вне карты · {Hours(s.OffMapWorkUs)}");
                Line($"Зарядов потрачено · {s.ChargesUsed}     Генераторы, включая запасные · израсходовано {s.FuelUsedMl:0.###} мл топлива, осталось {s.RemainingFuelMl:0.###} мл");
                Line($"Батареи, включая запасные · {s.InitialEnergyUj / 1e6m:0.##} → {s.RemainingEnergyUj / 1e6m:0.##} Дж     Станции · израсходовано {s.StationUsedUj / 1e6:0.##} Дж");
                Line($"Заявок в работе · {s.DeliveriesPending}     Обслуживание · в очереди {s.JobsWaiting}, выполняется {s.JobsWorking}\n");
            }
            Line("Вне карты игровые потери людей не оцениваются. Трудозатраты указаны суммарно для всех людей стороны.");
        }
        void Staff()
        {
            Line("Работа учитывается по назначенным обязанностям. Ожидание вызова, перерыв и сон считаются отдельно.");
            Line("Игровые потери учитываются при разрушении машины с людьми на карте. Вне карты потери не оцениваются.\n");
            if (people.Length == 0) Line("В этом сценарии людей нет.");
            foreach (var p in people.OrderBy(p => p.Side))
            {
                Title($"{p.Side}   /   {p.Id}   ·   {PersonProfile.Label(p.Duty)}" +
                    (p.LostUs is long lost ? $" в {Seconds(lost)}" : "") + $"   ·   {p.Vehicle ?? "вне карты"}");
                if (p.Job != null || p.Reservation != null) Line(p.Job ?? $"Резерв · {p.Reservation}");
                Line($"Работа на карте · {Hours(p.OnMapWorkUs)}     Вне карты · {Hours(p.OffMapWorkUs)}     Ожидание · {Hours(p.WaitUs)}");
                Line($"Перерыв · {Hours(p.BreakUs)}     Сон · {Hours(p.SleepUs)}     Утомление · {p.Fatigue:P1}     Дефицит сна · {p.SleepDebt:P1}\n");
            }
        }
        void Equipment()
        {
            foreach (var m in report.Equipment.OrderBy(m => m.Side))
            {
                var v = scenario.Vehicles.First(v => v.Vehicle == m.Vehicle);
                string status = m.Destroyed ? "Разрушена" : !m.Present ? "Вне карты" : !m.Ready ? "Не введена" : "На карте";
                Title($"{m.Side}   /   {m.Vehicle}   ·   {v.BuildId} в. {v.Version}   ·   {status}");
                Line($"Заряды · {m.InitialCharges} → {m.Charges}     Батареи · {m.InitialEnergyUj / 1e6m:0.##} → {m.Sources.Sum(x => x.EnergyUj) / 1e6m:0.##} Дж" +
                    $"     Топливо · {m.InitialFuelMl:0.###} → {m.Sources.Sum(x => x.FuelMl):0.###} мл");
                foreach (var (kind, reason) in m.Problems) Line($"{Device(kind)} · {reason}");
                foreach (var (id, state) in m.Damage.Parts)
                    if (state.Durability == 0 || state.OutageUntilUs > 0)
                        Line($"{id} · " + (state.Durability == 0 ? "выведен из строя" : $"временный отказ до {Seconds(state.OutageUntilUs)}"));
                if (m.Target is { } target) Line($"Движение к {PositionText(target)}");
                if (m.Mechanics.Active is { } active) Line($"Механическая операция · {active.PartId}");
                Line("");
            }
        }
        void Supply()
        {
            if (ledger.Balances.Length == 0) Line("Запасы не заданы.");
            foreach (var b in ledger.Balances)
            {
                var i = b.Item;
                Title($"{i.Warehouse}   /   {i.Id}   ·   {StockItem.Label(i.Kind)}");
                Line($"В начале · {i.Quantity} {i.Unit}     На складе · {b.Stored}     Из них в резерве · {b.Reserved}     Свободно · {b.Free}     {(i.Kind == StockKind.Person ? "Потери на карте" : "Списано")} · {report.Consumed.GetValueOrDefault(i.Id)}");
                if (i.Spare is { } spare) Line($"Экземпляр · {spare.Serial}     Прочность · {spare.Durability:0.###}     Энергия · {spare.EnergyUj / 1e6m:0.###} Дж");
                foreach (var r in ledger.Requests.Where(r => r.Order.Item == i.Id))
                {
                    var o = r.Order;
                    Line($"{o.Id} · {r.Author} → {o.Recipient} · {StockRequest.Label(r.Stage, i.Kind)} · остаток {r.Remaining}/{o.Quantity} {i.Unit}" +
                        (!trips.TryGetValue(o.Key, out var t) ? "" : t.DueUs is long due
                            ? $" · этап до {Seconds(due)}" : " · на перевозчике до прибытия"));
                    if (r.Reason != null) Line(r.Reason);
                }
                Line("");
            }
        }
        void Jobs()
        {
            Title($"Обслуживание   ·   {jobs.Length}");
            foreach (var j in jobs.OrderBy(j => j.Stage))
            {
                var w = j.Order;
                string stage = j.Stage switch
                {
                    WorkStage.Waiting => "В очереди",
                    WorkStage.Working when j.HandoverUntilUs != null => "Передача смены",
                    WorkStage.Working => "Выполняется",
                    WorkStage.Completed => "Завершено", _ => "Отменено"
                };
                Line($"\n{scenario.SideOf(w.Vehicle)}   /   {w.Site}   ·   {w.Id}   ·   {w.Vehicle} / {w.Part}   ·   {WorkOrder.Label(w.Kind)}   ·   {stage}");
                Line($"В очереди с {Seconds(j.QueuedUs)}" + (j.StartedUs is long start ? $"   ·   начало {Seconds(start)}" : "") +
                    (j.EndUs is long end ? $"   ·   конец {Seconds(end)}" : ""));
                if (j.HandoverUntilUs is long until)
                    Line($"{j.PreviousWorker} → {j.Worker} · передача до {Seconds(until)}");
                else if (j.Worker != null) Line($"Исполнитель · {j.Worker}");
                if (j.Stage is WorkStage.Waiting or WorkStage.Working)
                    Line($"Осталось базовой работы · {Seconds(j.RemainingUs)}");
                if (j.Reason != null) Line(j.Reason);
            }
            foreach (var w in episode.Fields.Capture().Work)
                Line($"{w.Vehicle} · работы на участке {w.Site} · команда №{Message.Number(w.CommandId)}" +
                    (w.Part == null ? "" : $" · {w.Part} · {w.Load}") + $" · до {Seconds(w.DueUs)}");
            Title($"\nВоздействия в пути   ·   {report.Effects.Length}     Действующие зоны   ·   {episode.Fields.Zones.Count}");
            foreach (var e in report.Effects)
                Line($"{e.Command.Vehicle} · {e.Profile.Load.Name} · ключ {e.Command.Id} · " +
                    (e.DropPart != null ? $"груз «{e.DropPart}» · ожидается контакт" :
                        e.Profile.Delivery.Mode == DeliveryMode.Drop ? $"подготовка до {Seconds(e.DueUs)}" :
                        $"результат в {Seconds(e.DueUs)}"));
            foreach (var z in episode.Fields.Zones)
                Line($"{z.Vehicle} · {(z.Profile.Light > 0 ? "Свет" : "Завеса")} · ключ {z.CommandId} · действует до {Seconds(z.UntilUs)}");
            Title($"\nСмена управления   ·   {episode.Preparations.Count}");
            foreach (var h in episode.Preparations)
                Line($"{h.Request.Vehicle} · {FunctionProfile.Label(h.Request.Function)} → {h.Request.Candidate} · до {Seconds(h.DueUs)}");
            Title($"\nВыносные узлы   ·   незавершённых операций {report.NodeJobs.Length}");
            foreach (var j in report.NodeJobs)
                Line($"{j.Vehicle} · {(j.Deploy ? "развёртывание узла" : "переключение на узел")} {j.Part} · " +
                    $"команда №{Message.Number(j.CommandId)} · осталось {Seconds(j.RemainingUs)}");
            Title($"\nСвязь   ·   {report.Messages.Length} передач и ожиданий");
            foreach (var m in report.Messages)
                Line($"{m.Side}   /   {m.Stage}   ·   {m.Sender} №{Message.Number(m.Id)} → {string.Join(", ", m.Recipients)}   ·   срок {Seconds(m.DeadlineUs)}");
        }
        void Setup()
        {
            var env = scenario.Environment;
            Title($"{episode.Terrain.Name}   /   {scenario.Map}   ·   старт {TimeSpan.FromSeconds(env.StartSecond):hh\\:mm\\:ss}");
            Line($"{episode.RunDescription}   ·   интервал {Seconds(scenario.IntervalUs)}   ·   зерно {scenario.Seed}");
            Line($"Свет днём {env.DayLight:P0}   ·   ночью {env.NightLight:P0}");
            foreach (var w in env.Weather) Line($"С {Seconds(w.AtUs)} · туман {w.Fog:P0} · облачность {w.Clouds:P0} · высота {w.CloudBaseM} м");
            Title("\nУчастники   /   версия программы   ·   запрошено действий   ·   пропущено решений");
            foreach (var a in scenario.Actors)
                Line($"{a.Side} · {a.Actor} · {Organization.RoleName(a.Role)} · {a.Program.Id} в. {a.Program.Version}   ·   {report.Actions.GetValueOrDefault(a.Actor)}   ·   {report.Missed.GetValueOrDefault(a.Actor)}");
            Title("\nНачальное размещение   /   версия сборки");
            foreach (var v in scenario.Vehicles)
            {
                var reserve = scenario.Stock.FirstOrDefault(i => i.Kind == StockKind.Equipment && i.Id == v.Vehicle);
                string location = v.Mount is { } mount
                    ? $"на носителе «{mount.Carrier}» · смещение X {mount.Offset.X:0.###}   Y {mount.Offset.Y:0.###}   Z {mount.Offset.Z:0.###} м"
                    : reserve == null ? $"на карте · {PositionText(v.Start.Position)}"
                    : $"в резерве · {reserve.Warehouse} · точка ввода · {PositionText(v.Start.Position)}";
                Line($"{v.Vehicle} · {v.BuildId} в. {v.Version} · {location}");
            }
        }

        var browse = Put(new LineEdit { Name = "EventNumber", PlaceholderText = "№ события" }, 28, 157, 152, 40);
        var box = new StyleBoxFlat { BgColor = Colors.White, BorderColor = Rule };
        box.SetBorderWidthAll(1);
        box.SetCornerRadiusAll(5);
        box.SetContentMarginAll(8);
        browse.AddThemeStyleboxOverride("normal", box);
        browse.AddThemeColorOverride("font_color", Ink);
        browse.AddThemeColorOverride("font_placeholder_color", Muted);
        StyleTextSelection(browse);
        browse.AddThemeColorOverride("caret_color", Teal);
        var go = SheetButton("Открыть", 190, 157, 120);
        var back = SheetButton("‹ Раньше", 321, 157, 130);
        var next = SheetButton("Позже ›", 462, 157, 130);
        var index = SheetButton("К подборке", 603, 157, 155);
        var status = CaptionAt("", 772, 154, 360, 44, Muted);
        int first = 1;
        const int pageSize = 12;
        void Reset()
        {
            text.Clear();
            text.ScrollToLine(0);
        }
        void Highlights()
        {
            Reset();
            status.Text = $"В журнале {episode.Events.Count} событий";
            next.Disabled = back.Disabled = true;
            Title("Решения, вмешательства, отказы и последствия");
            Line("По каждому типу и источнику показаны первое и последнее события. Откройте номер для просмотра журнала.\n");
            foreach (var h in report.Highlights)
            {
                text.PushColor(Teal);
                text.PushMeta(h.Order);
                text.AddText($"№{h.Order}   ·   {Seconds(h.TimeUs)}   ·   {h.Source}");
                text.Pop();
                text.Pop();
                Line($"   {h.Detail}");
            }
        }
        void BrowseJournal(int number)
        {
            var events = episode.Events;
            if (number < 1 || number > events.Count)
            {
                status.Text = $"Укажите номер от 1 до {events.Count}";
                return;
            }
            first = number;
            browse.Text = first.ToString();
            int end = Math.Min(first + pageSize - 1, events.Count);
            back.Disabled = first == 1;
            next.Disabled = end == events.Count;
            status.Text = $"События {first}–{end} из {events.Count}";
            Reset();
            for (int i = first; i <= end; i++)
            {
                var e = events[i - 1];
                Title($"№{i}   ·   {Seconds(e.TimeUs)}   ·   {e.Source}" +
                    (e.Audience != null && e.Audience != e.Source ? $" → {e.Audience}" : "") +
                    (e.CommandId is long id ? $"   ·   ключ {id}" : ""));
                Line(e.Detail);
                if (e.Input is { } input && e.Decision is { } decision)
                {
                    var brief = input.Brief;
                    Line($"Цикл {decision.Cycle}, попытка {decision.Attempt}   ·   вводные на {Seconds(input.NowUs)}");
                    Line($"Устав №{brief.Charter.Revision} · {brief.Charter.Text}");
                    Line($"Указание №{brief.DirectiveRevision} · {brief.Directive?.Text ?? "нет"}");
                    foreach (var task in brief.Tasks) Line(TaskDescription(task));
                    if (input.Self is { } state)
                    {
                        string position = PositionTime(state) is not { } time ? "Положение неизвестно" :
                            state.NavigationAvailable ? PositionText(state.Pose.Position) :
                            $"Последняя позиция на {Seconds(time)} · {PositionText(state.Pose.Position)}";
                        Line($"Снимок №{state.Sequence} · замер в {Seconds(state.SampleUs)} · {position}");
                    }
                    if (input.Contact is { } c) Line($"Отметка · {c.Source} · {PositionText(c.Estimate)} ± {c.ErrorM:0.##} м · {Seconds(c.SampleUs)}");
                    foreach (var f in input.Feedback) Line($"Ответ · {Seconds(f.TimeUs)} · {f.Source} · {f.Detail}");
                    foreach (var action in decision.Reply?.Actions ?? []) Line($"Запрос · {ActionText(action, input)}");
                }
                Line("");
            }
        }
        text.MetaClicked += number => BrowseJournal(number.AsInt32());
        void Find(string number) => BrowseJournal(int.TryParse(number, out int n) ? n : 0);
        browse.TextSubmitted += Find;
        go.Pressed += () => Find(browse.Text);
        back.Pressed += () => BrowseJournal(Math.Max(1, first - pageSize));
        next.Pressed += () => BrowseJournal(first + pageSize);
        index.Pressed += Highlights;
        (string Label, Action Render)[] tabs = [("Цели", Goals), ("Обзор", Summary), ("Люди", Staff), ("Техника", Equipment),
            ("Поставки", Supply), ("Работы и связь", Jobs), ("Условия", Setup), ("Журнал", Highlights)];
        var buttons = new Button[tabs.Length];
        for (int i = 0; i < tabs.Length; i++)
        {
            int tab = i;
            buttons[i] = SheetButton(tabs[i].Label, 24 + i * 140, 96, 132, () => SelectTab(tab));
        }
        void SelectTab(int i)
        {
            bool journal = i == tabs.Length - 1;
            foreach (var c in new Control[] { browse, go, back, next, index, status }) c.Visible = journal;
            map.Visible = i == 0;
            text.Position = new(map.Visible ? 588 : 28, journal ? 219 : 155);
            text.Size = new(map.Visible ? 546 : 1100, journal ? 444 : 508);
            for (int n = 0; n < buttons.Length; n++) Paint(buttons[n], n == i ? Teal : new("e0ebe5"), n == i ? Colors.White : Ink);
            Reset();
            tabs[i].Render();
        }
        SelectTab(0);
    }

    private static string ActionText(ActorAction a, ActorView input) => a switch
    {
        { Command.Remote: { } node } => $"{a.Vehicle ?? input.Assignment?.Vehicle} · " +
            $"{(node.Deploy ? "Развернуть" : "Переключиться на")} узел {node.Part}",
        { Command: { } c } => $"{a.Vehicle ?? input.Assignment?.Vehicle} · {Device(c.Function)} · {PositionText(c.Target)}",
        { Task: { } t } => $"задача {t.Id} → {t.Recipient} · {t.Text}",
        { Handover: { } h } => $"{h.Vehicle} · {FunctionProfile.Label(h.Function)} → {h.Candidate}",
        { PermissionChange: { } p } => $"{p.Key.Actor} · {Permission.Label(p.Key.Kind)} · {(p.Allow ? "разрешить" : "отозвать")}",
        { StockQuery: { } q } => $"учёт · {q.Warehouse} · {q.Scope}",
        { Stock: { WithdrawReturn: not null } hold } => $"оставить на месте · {hold.Warehouse} · {hold.Id} · {hold.Item}",
        { Stock: { } o } => $"{(o.Cancel ? "отмена" : "заявка")} · {o.Warehouse} · {o.Id} · {o.Item} × {o.Quantity} → {o.Recipient}",
        { Send: { } s } => $"письмо → {s.Address} · {s.Text}",
        { Edit: { } e } => $"изменение записи {e.Id} · {e.Text}",
        _ => $"чтение раздела {a.Read}"
    };
}
