using Godot;

namespace Nrtk;

public partial class Battle
{
    private static string Seconds(long us) => $"{us / 1e6:0.######} с";
    private static string Hours(double us) => us < 3_600_000_000 ? $"{us / 1e6:0.#########} с" : $"{us / 3.6e9:0.###} ч";

    private const string WorkloadNote = "При совмещении обязанностей время работы считается один раз. Нагрузка зависит от обязанностей и действий.";

    private static string? Workload(PersonState p)
    {
        long elapsed = p.OnMapWorkUs + p.OffMapWorkUs;
        return elapsed == 0 ? null : $"Всего работы · {Hours(elapsed)}     Эквивалент при полной нагрузке · {Hours(p.EffortUs)}";
    }

    private static string Device(FunctionKind f) => f switch
    {
        FunctionKind.Drive => "Движение", FunctionKind.Camera => "Датчики",
        FunctionKind.Controller => "Контроллер", FunctionKind.Payload => "Нагрузка",
        FunctionKind.Radio => "Связь", FunctionKind.Mechanics => "Механизмы", _ => "Неизвестная функция"
    };

    private void ShowResultEvidence()
    {
        if (!episode.Finished) return;
        var actor = perspectives[role];
        ShowSheet("");
        Put(AtlasUi.Brand(() => { CloseSheet(); ShowHome(); }), 20, 11, 128, 54);
        Put(new ColorRect { Color = new("59706a") }, 164, 25, 1, 26);
        Put(AtlasUi.ActionButton("‹ К краткому итогу", () => { RemoveSheet(); ShowResults(); },
            AtlasUi.Deep, AtlasUi.White), 189, 18, 260, 40);
        if (actor == null && roles.ItemCount == 1)
            Put(AtlasUi.Text(roles.GetItemText(role), 16, Colors.White, true), 460, 18, 284, 40);
        if (roles.ItemCount > 1)
        {
            var choice = Put(new OptionButton
            {
                Name = "ResultRole", FitToLongestItem = false, ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            }, actor == null ? 460 : 288, actor == null ? 18 : 88, actor == null ? 284 : 243, 40);
            AtlasUi.StyleChoice(choice);
            for (int i = 0; i < roles.ItemCount; i++) choice.AddItem(roles.GetItemText(i));
            choice.Select(role);
            choice.TooltipText = $"Чьи сведения   ·   {choice.Text}";
            choice.ItemSelected += index =>
            {
                RemoveSheet();
                ChangeRole((int)index);
                ShowResultEvidence();
                sheet!.GetNode<OptionButton>("ResultRole").GrabFocus();
            };
        }
        sheet!.Color = AtlasUi.Paper;
        var mapSize = new Vector2I(535, 503);
        Control PlaceMap(Control canvas) => Put(canvas, 24, 155, mapSize.X, mapSize.Y);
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
            Title($"{TeamPresentation.Name(result.Side)}   /   " + (result.Achieved ? "Цель достигнута" : "Цель не достигнута"));
            Line(result.Reason);
        }
        if (actor != null)
        {
            // A session sheet can clear the desk cache. Resolve this participant afresh.
            var recipient = episode.View(actor.Actor);
            var marks = ActorSymbols(recipient, TeamSides).ToList();
            Put(SummaryMap(mapSize, recipient.Map!, recipient.NowUs, marks), 12, 167, mapSize.X, mapSize.Y);
            ShowActorResult(episode.ActorResult(actor.Actor), actor, text, marks.Any(m => m.Kind == SummaryKind.Unit));
            ResultActions();
            return;
        }

        const string slotNote = "Запись относится к месту установки. После замены там может стоять другая деталь.";
        var report = episode.ResearchResults();
        var destroyed = report.Equipment.Where(m => m.Destroyed).Select(m => m.Vehicle).ToHashSet();
        var map = PlaceMap(CreateResearchMap(mapSize, destroyed));
        var losses = episode.ResearchLosses();
        var scenario = episode.Scenario;
        var ledger = episode.Inventory;
        var trips = episode.Trips.ToDictionary(t => t.Key);
        var jobs = episode.Jobs;
        var people = episode.People;
        static string Moment(long us) => us < 3_600_000_000 ? Seconds(us) : $"{AtlasUi.ElapsedClock(us)} от старта";
        static string PartName(AssemblyDesign design, string id)
        {
            string name = WorkshopNames.Part(design, id);
            return name == id ? id : $"{name} ({id})";
        }

        void Position(ContestRules contest, CandidateResult[] rows)
        {
            var defenders = rows.Where(c => c.Side != scenario.EndWhen).ToArray();
            var holding = defenders.Where(c => c.Achieved).ToArray();
            int attackers = rows.Count(c => c.Side == scenario.EndWhen && c.Achieved);
            Title($"В круге на финише   ·   {Seconds(episode.NowUs)}");
            Line($"Засчитаны   ·   атака {attackers} из {rows.Length - defenders.Length}   ·   оборона {holding.Length} из {defenders.Length}");
            if (holding.Length == 1) Line($"«{holding[0].Vehicle}» блокирует захват.");
            else if (holding.Length > 1) Line("Машины обороны блокируют захват.");
            else if (attackers == 0) Line("В круге нет подходящих машин атаки.");
            if (contest.Kind == BattleKind.Endurance)
            {
                var survivors = defenders.Where(c => !destroyed.Contains(c.Vehicle)).Select(c => c.Vehicle).ToArray();
                Line("Уцелевшие машины обороны   ·   " + (survivors.Length == 0 ? "нет" : string.Join(", ", survivors)));
            }
            Line($"Для захвата нужно, чтобы {contest.CaptureSeconds} с подряд в круге засчитывались только машины атаки.");
            CaptureTimeline(contest.Kind, null, Title, Line);

            var area = scenario.Goals.Single(g => g.Side != scenario.EndWhen);
            Title($"\nМашины на финише   ·   радиус круга {area.RadiusM} м");
            Line("Засчитываются только машины с опорой на суше.");
            foreach (var goal in scenario.Goals.OrderBy(g => g.Side == scenario.EndWhen))
            {
                Title($"{(goal.Side == scenario.EndWhen ? "Атака" : "Оборона")}   ·   {TeamPresentation.Name(goal.Side)}");
                Line(GoalCondition(goal.Function));
                foreach (var c in rows.Where(c => c.Side == goal.Side))
                {
                    string status = destroyed.Contains(c.Vehicle) ? "основа разрушена" : !c.Present ? "вне карты" :
                        c.Achieved ? "в круге, засчитана" : !c.InArea ? "вне круга" : $"в круге, не засчитана · {c.Problem}";
                    Line($"{c.Vehicle}   ·   {status}");
                }
            }
        }
        void Goals()
        {
            if (scenario.Contest is { } contest)
            {
                foreach (var outcome in episode.Results)
                {
                    string roleName = outcome.Side == scenario.EndWhen ? "Атака" : "Оборона";
                    Title($"{roleName}   ·   {TeamPresentation.Name(outcome.Side)}   ·   {(outcome.Achieved ? "Победа" : "Поражение")}");
                }
                ContestFacts(contest.Kind, episode.Results[0].Reason, scenario.DurationUs, Title, Line);
                if (losses.Length > 0) Line("Расчёт потерь по деталям — на вкладке «Техника».");
                if (episode.ResearchPosition() is { Length: > 0 } rows) Position(contest, rows);
                Title("\nЧто проверить в следующем бою");
                Line(ContestRetry(contest.Kind));
                return;
            }
            Title($"{episode.Terrain.Name}   ·   {Seconds(episode.NowUs)}" +
                (episode.EndedEarly ? "   ·   досрочное завершение" : "   ·   конец боя"));
            foreach (var goal in scenario.Goals)
            {
                var outcome = episode.Results.Single(r => r.Side == goal.Side);
                Title($"\n{TeamPresentation.Name(goal.Side)}   ·   " + (outcome.Achieved ? "Цель достигнута" : "Цель не достигнута"));
                Line(GoalCondition(goal.Function));
                var candidates = report.Candidates.Where(c => c.Side == goal.Side).ToArray();
                foreach (var c in candidates)
                {
                    string position = !c.Present ? "вне карты" : !c.InArea ? "вне зоны" :
                        $"в зоне · {c.Problem ?? "функция доступна"}";
                    Line($"{c.Vehicle}   ·   {position}");
                    if (goal.Function != FunctionKind.Payload || !c.InArea || c.Achieved) continue;
                    var hits = episode.ResearchPayloadLosses(c.Vehicle).OrderBy(e => e.Hit.Order).ToArray();
                    if (hits.Length == 0) continue;
                    foreach (var (name, slot, hit) in hits)
                    {
                        string label = name == slot ? name : $"«{name}» ({slot})";
                        EventLink(hit.Order, $"Открыть №{hit.Order} ›   ·   {Seconds(hit.TimeUs)}   ·   потеря узла {label}");
                        Line("");
                    }
                    Line(slotNote);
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
                Line($"Батареи, включая запасные · {s.InitialEnergyUj / 1e6m:0.##} → {s.RemainingEnergyUj / 1e6m:0.##} Дж     Станции · израсходовано {s.StationUsedUj / 1e6:0.##} Дж, осталось {s.StationRemainingUj / 1e6:0.##} Дж");
                Line($"Заявок в работе · {s.DeliveriesPending}     Обслуживание · в очереди {s.JobsWaiting}, выполняется {s.JobsWorking}\n");
            }
            Line("Вне карты игровые потери людей не оцениваются. Трудозатраты указаны суммарно для всех людей стороны.");
        }
        void Staff()
        {
            if (people.Length == 0)
            {
                Line("В этом сценарии людей нет.");
                return;
            }
            Title($"Люди   ·   {people.Length}     /     Утомление и недосып на старте → последнее состояние");
            Line(WorkloadNote);
            Line("Ожидание вызова, перерыв и сон считаются отдельно.");
            Line("Игровые потери учитываются при разрушении машины с людьми на карте. Вне карты потери не оцениваются.");
            var profiles = scenario.Personnel().ToDictionary(p => p.Id);
            var roles = scenario.Actors.Where(a => a.Human).ToDictionary(a => a.Actor, a => Organization.RoleName(a.Role));
            foreach (var p in people.OrderBy(p => p.Side))
            {
                var profile = profiles[p.Id];
                string role = roles.GetValueOrDefault(p.Id, profile.Operator ? "Оператор" : "");
                string job = (role == "" ? "" : $"   ·   {role}") + (profile.Technician ? "   ·   техник" : "");
                string place = p.InStock && p.Reservation == null ? "на складе" : p.Vehicle ?? "вне карты";
                Title($"\n{TeamPresentation.Name(p.Side)}   /   {p.Id}{job}   ·   {place}   ·   {PersonProfile.Label(p.Duty)}" +
                    (p.LostUs is long lost ? $" в {Moment(lost)}" : ""));
                if (p.Job != null) Line(p.Job);
                if (p.Reservation != null) Line($"Заявка   ·   {p.Reservation}");
                if (Workload(p) is { } workload) Line(workload);
                Line($"Работа на карте · {Hours(p.OnMapWorkUs)}     Вне карты · {Hours(p.OffMapWorkUs)}     Ожидание · {Hours(p.WaitUs)}");
                Line($"Перерыв · {Hours(p.BreakUs)}     Сон · {Hours(p.SleepUs)}     " +
                    $"Утомление · {profile.Fatigue:P1} → {p.Fatigue:P1}     Недосып · {profile.SleepDebt:P1} → {p.SleepDebt:P1}");
            }
        }
        void Equipment()
        {
            var vehicles = scenario.Vehicles.ToDictionary(v => v.Vehicle);
            if (losses.Length > 0)
            {
                Title("Потери по исходным машинам и запасам");
                Line("В расчёт входят детали, которые впервые вывел из строя противник. Ремонт и замена не отменяют потерю.");
                Line("Расход топлива и зарядов в сумму не входит.");
                var spares = scenario.Stock.Select(i => i.Spare?.Serial).ToHashSet();
                foreach (var group in losses.GroupBy(x => (x.Side, x.Part.Item, Spare: spares.Contains(x.Part.Serial))))
                {
                    var (side, item, spare) = group.Key;
                    string source = spare ? $"Запас «{item}»" : $"{item}   ·   {vehicles[item].BuildId}";
                    Title($"{TeamPresentation.Name(side)}   /   {source}   ·   {group.Sum(x => x.Part.Amount)} кр.");
                    Line(string.Join("   ·   ", group.Select(x => $"{x.Part.Detail} {x.Part.Amount} кр.")));
                }
                Line("");
            }
            Title("Машины на финише   /   Запасы на старте → остаток");
            foreach (var m in report.Equipment.OrderBy(m => m.Side))
            {
                var v = vehicles[m.Vehicle];
                string status = m.Destroyed ? "Разрушена" : !m.Present ? "Вне карты" : !m.Ready ? "Не введена" : "На карте";
                Title($"{TeamPresentation.Name(m.Side)}   /   {m.Vehicle}   ·   {v.BuildId} в. {v.Version}   ·   {status}");
                Line($"Заряды · {m.InitialCharges} → {m.Charges}     Батареи · {m.InitialEnergyUj / 1e6m:0.##} → {m.Sources.Sum(x => x.EnergyUj) / 1e6m:0.##} Дж" +
                    $"     Топливо · {m.InitialFuelMl:0.###} → {m.Sources.Sum(x => x.FuelMl):0.###} мл");
                foreach (var (kind, reason) in m.Problems) Line($"{(kind == FunctionKind.Payload ? "Модуль нагрузки" : Device(kind))} · {reason}");
                var faults = m.Damage.Parts.Where(p => p.Value.Durability == 0 || p.Value.OutageUntilUs > 0).ToArray();
                var info = m.Present && (faults.Length > 0 || m.Mechanics.Active != null) ? episode.Inspect(m.Vehicle) : null;
                foreach (var (id, state) in faults)
                {
                    string label = info == null ? id : PartName(info.Design, id);
                    Line($"{label} · " + (state.Durability == 0 ? "узел выведен из строя" : $"временный отказ до {Moment(state.OutageUntilUs)}"));
                }
                if (m.Target is { } target) Line($"Движение к {PositionText(target)}");
                if (m.Damage.CarrierSpent) Line("Одноразовый носитель израсходован.");
                if (m.Mechanics.Active is { } active)
                {
                    var part = info?.Design.Get(active.PartId);
                    string operation = part is { Parent: null } && active.Action == MechanicalAction.Release
                        ? $"падение груза «{active.PartId}»" : MechanicalText(active, part?.Profile.Joint);
                    Line($"Не завершено · {operation}" +
                        (info?.MechanicalWaiting == true ? " · ожидание питания или канала управления" : ""));
                }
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
                    Line($"{o.Id}   ·   {r.Author} → {o.Recipient}   ·   {r.StageLabel(i.Kind)}   ·   остаток {r.Remaining} из {o.Quantity} {i.Unit}");
                    string when = $"Последнее изменение · {Moment(r.ChangedUs)}";
                    if (trips.TryGetValue(o.Key, out var trip))
                        when += trip.DueUs is long due ? $"   ·   срок этапа {Moment(due)}" : "   ·   на перевозчике, срок прибытия неизвестен";
                    Line(when);
                    if (r.ReturnFrom != null) Line("Возврат запрошен. Машина ещё не выехала.");
                    if (r.Exchange is { } swap)
                        Line($"Замена в {Moment(swap.AtUs)}   ·   сняли {swap.RemovedSerial}   ·   установили {swap.InstalledSerial}");
                    if (r.RepairSerial != null) Line($"Экземпляр для ремонта · {r.RepairSerial}");
                    if (r.Reason != null) Line(r.Reason);
                }
                Line("");
            }
        }
        void Jobs()
        {
            var present = report.Equipment.Where(m => m.Present).Select(m => m.Vehicle).ToHashSet();
            Dictionary<string, AssemblyDesign> designs = [];
            string WorkPart(WorkOrder order)
            {
                if (order.Kind == WorkKind.RepairStock || !present.Contains(order.Vehicle)) return order.Part;
                if (!designs.TryGetValue(order.Vehicle, out var design))
                    designs[order.Vehicle] = design = episode.Inspect(order.Vehicle).Design;
                return PartName(design, order.Part);
            }
            Title($"Обслуживание   ·   записей на финише {jobs.Length}     /     {Moment(episode.NowUs)}");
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
                string side = scenario.WorkSites.Single(s => s.Id == w.Site).Side;
                Title($"\n{TeamPresentation.Name(side)}   /   {w.Site}   ·   {w.Id}   ·   {w.Vehicle} / {WorkPart(w)}   ·   {WorkOrder.Label(w.Kind)}   ·   {stage}");
                if (j.Request is { } key) Line($"Заявка · {key.Warehouse} / {key.Id}");
                string finish = j.Stage switch
                {
                    WorkStage.Working => "по плану до",
                    WorkStage.Completed => "завершено в",
                    _ => "отменено в"
                };
                string startLabel = j.HandoverUntilUs == null ? "последний этап" : "передача";
                Line($"Постановка в очередь · {Moment(j.QueuedUs)}" +
                    (j.StartedUs is long start ? $"   →   {startLabel} с {Moment(start)}" : "") +
                    (j.EndUs is long end ? $"   →   {finish} {Moment(end)}" : ""));
                var (untilWhat, at) = j.Stage switch
                {
                    WorkStage.Completed => ("завершения", j.EndUs!.Value),
                    WorkStage.Cancelled => ("отмены", j.EndUs!.Value),
                    _ => ("конца боя", episode.NowUs)
                };
                string elapsed = $"От постановки до {untilWhat} · {Hours(at - j.QueuedUs)}";
                // A restart replaces StartedUs. Earlier time can include work and handovers as well as waiting.
                if (j.Stage is WorkStage.Completed or WorkStage.Working && j.HandoverUntilUs == null &&
                    j.StartedUs is long since && since >= j.QueuedUs && since <= at)
                {
                    if (since > j.QueuedUs) elapsed += $"   ·   до последнего этапа {Hours(since - j.QueuedUs)}";
                    elapsed += $"   ·   работа на последнем этапе {Hours(at - since)}";
                }
                Line(elapsed);
                if (j.HandoverUntilUs is long until)
                    Line($"{j.PreviousWorker} → {j.Worker} · передача до {Moment(until)}");
                else if (j.Worker != null)
                    Line(j.Stage == WorkStage.Cancelled ? $"Назначен на момент отмены · {j.Worker}" : $"Исполнитель · {j.Worker}");
                else if (j.RequestedWorker != null) Line($"Запрошен техник · {j.RequestedWorker}");
                Line($"Базовая длительность · {Hours(w.DurationUs)}" +
                    (j.Stage is WorkStage.Waiting or WorkStage.Working ? $"   ·   осталось базовой работы · {Hours(j.RemainingUs)}" : ""));
                if (j.Reason != null) Line(j.Reason);
            }
            foreach (var w in episode.Fields.Capture().Work)
                Line($"{w.Vehicle} · работы на участке {w.Site} · команда №{Message.Number(w.CommandId)}" +
                    (w.Part == null ? "" : $" · {w.Part} · {w.Load}") + $" · до {Moment(w.DueUs)}");
            var workEvents = report.Highlights.Where(h => h.Kind is "work-start" or "work-handover" or "work-end" or "work-cancel")
                .ToLookup(h => h.Source);
            if (workEvents.Count > 0)
            {
                Title("\nЖурнал работ   ·   первые и последние записи каждого типа по объектам");
                Line("Сверьте название работы в записи. Расчёт времени ищите в начале работы или при передаче.");
                foreach (var group in workEvents)
                {
                    text.AddText(group.Key);
                    foreach (var h in group)
                    {
                        string stage = h.Kind switch
                        {
                            "work-start" => "начало", "work-handover" => "передача",
                            "work-end" => "завершение", _ => "отмена"
                        };
                        text.AddText("   ·   ");
                        EventLink(h.Order, $"{stage} {Moment(h.TimeUs)}   №{h.Order}");
                    }
                    Line("");
                }
            }
            Title($"\nНезавершённые воздействия   ·   {report.Effects.Length}     Действующие зоны   ·   {episode.Fields.Zones.Count}");
            foreach (var e in report.Effects)
            {
                string vehicle = e.Command.Vehicle;
                string stage = e.Profile.Delivery.Mode switch
                {
                    DeliveryMode.SingleUse => $"подготовка одноразового носителя до {Moment(e.DueUs)}",
                    DeliveryMode.Drop when e.DropPart == null => $"подготовка сброса до {Moment(e.DueUs)}",
                    DeliveryMode.Drop => $"груз «{e.DropPart}» · " +
                        (present.Contains(vehicle) &&
                         episode.Inspect(vehicle).Design.Get(e.DropPart).Parent != null
                            ? "ещё на креплении" : "ожидается контакт"),
                    _ => $"в пути · расчёт результата в {Moment(e.DueUs)}"
                };
                Line($"{vehicle} · {e.Profile.Load.Name} · ключ {e.Command.Id} · {stage}");
            }
            foreach (var z in episode.Fields.Zones)
                Line($"{z.Vehicle} · {(z.Profile.Light > 0 ? "Свет" : "Завеса")} · ключ {z.CommandId} · действует до {Moment(z.UntilUs)}");
            Title($"\nСмена управления   ·   незавершённых передач {episode.Preparations.Count}");
            foreach (var h in episode.Preparations)
                Line($"{h.Request.Vehicle} · {FunctionTitle(h.Request.Function)} → {h.Request.Candidate ?? "снять назначение"}" +
                    $" · с {Moment(h.StartedUs)} до {Moment(h.DueUs)}");
            var final = report.Equipment.ToDictionary(m => m.Vehicle, m => m.Control);
            var humans = scenario.Actors.Where(a => a.Human).Select(a => a.Actor).ToHashSet();
            string Holder(string? name) => name == null ? "не назначен" : $"{name} ({(humans.Contains(name) ? "человек" : "автоматика")})";
            var changes = new List<string>();
            foreach (var f in scenario.ExplicitControl().Functions)
            {
                var grant = final[f.Vehicle].For(f.Function);
                if (grant.Number > 1)
                    changes.Add($"{f.Vehicle} · {FunctionTitle(f.Function)} · №1 {Holder(f.Actor)} → №{grant.Number} {Holder(grant.Actor)}");
            }
            if (changes.Count > 0)
            {
                Title("Назначения, которые менялись   ·   старт → финиш");
                foreach (string change in changes) Line(change);
                Line("Промежуточные изменения ищите в «Журнале» по машине и номеру назначения.");
            }
            Title($"\nВыносные узлы   ·   незавершённых операций {report.NodeJobs.Length}");
            foreach (var j in report.NodeJobs)
                Line($"{j.Vehicle} · {(j.Deploy ? "развёртывание узла" : "переключение на узел")} {j.Part} · " +
                    $"команда №{Message.Number(j.CommandId)} · осталось {Hours(j.RemainingUs)}");
            var expired = report.Highlights.Where(h => h.Kind == "expired").ToArray();
            if (expired.Length > 0)
            {
                Title("\nСвязь   /   Истёк срок доставки   ·   отметки из подборки");
                foreach (var h in expired)
                {
                    EventLink(h.Order, $"№{h.Order}   ·   {Moment(h.TimeUs)}   ·   {h.Source}");
                    Line($"   ·   {h.Detail}");
                }
            }
            Title($"\nСвязь   /   На финише   ·   {report.Messages.Length} передач и ожиданий");
            foreach (var m in report.Messages)
            {
                string side = string.IsNullOrEmpty(m.Side) ? "" : $"{TeamPresentation.Name(m.Side)}   /   ";
                string transit = m.DueUs is long due ? $"   ·   следующий узел по расчёту в {Moment(due)}" : "";
                Line($"{side}{m.Stage}   ·   {m.Sender} №{Message.Number(m.Id)} → {string.Join(", ", m.Recipients)}" +
                    $"{transit}   ·   срок истекает в {Moment(m.DeadlineUs)}" +
                    (m.DueUs >= m.DeadlineUs ? "   ·   По расчёту не успеет к сроку" : ""));
            }
        }
        void Setup()
        {
            var env = scenario.Environment;
            Title($"{episode.Terrain.Name}   /   {scenario.Map}   ·   старт {TimeSpan.FromSeconds(env.StartSecond):hh\\:mm\\:ss}");
            Line($"{episode.RunDescription}   ·   интервал {Seconds(scenario.IntervalUs)}   ·   зерно {scenario.Seed}");
            Line($"Свет днём {env.DayLight:P0}   ·   ночью {env.NightLight:P0}");
            foreach (var w in env.Weather) Line($"С {Moment(w.AtUs)} · туман {w.Fog:P0} · облачность {w.Clouds:P0} · высота {w.CloudBaseM} м");
            Title("\nУчастники и программы");
            foreach (var a in scenario.Actors)
            {
                string vehicle = string.IsNullOrEmpty(a.Vehicle) ? "" : $"   ·   основная машина «{a.Vehicle}»";
                Line($"{TeamPresentation.Name(a.Side)} · {a.Actor} · {Organization.RoleName(a.Role)} ({(a.Human ? "человек" : "автоматика")}){vehicle}");
                Line($"{a.Program.Id} в. {a.Program.Version}   ·   запросов действий {report.Actions.GetValueOrDefault(a.Actor)}   ·   пропущено решений {report.Missed.GetValueOrDefault(a.Actor)}");
            }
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

        var browse = Put(new LineEdit
        {
            Name = "EventNumber", PlaceholderText = "№ события", KeepEditingOnTextSubmit = true
        }, 28, 154, 142, 40);
        AtlasUi.StyleField(browse);
        var go = SheetButton("Открыть", 178, 154, 110);
        AtlasUi.Paint(go, AtlasAction.Primary);
        var back = SheetButton("‹ Раньше", 306, 154, 120);
        var next = SheetButton("Позже ›", 434, 154, 120);
        var index = SheetButton("К подборке", 562, 154, 134);
        foreach (var button in new[] { back, next, index }) AtlasUi.Paint(button, AtlasAction.Secondary);
        var status = Put(AtlasUi.Text("", 15, Muted, true), 712, 154, 420, 40);
        status.HorizontalAlignment = HorizontalAlignment.Right;
        Put(new ColorRect { Color = Rule }, 24, 143, 1112, 1);
        Control[] journalControls = [browse, go, back, next, index, status];
        int current = -1, first = 0;
        const int pageSize = 12;
        (string Label, Action Render)[] tabs = [("Цели", Goals), ("Обзор", Summary), ("Люди", Staff), ("Техника", Equipment),
            ("Поставки", Supply), ("Работы и связь", Jobs), ("Условия", Setup), ("Журнал", Highlights)];
        int journal = tabs.Length - 1;
        var buttons = new Button[tabs.Length];
        var offsets = new double[tabs.Length];
        for (int i = 0; i < tabs.Length; i++)
        {
            int tab = i;
            buttons[i] = Put(AtlasUi.ActionButton(tabs[i].Label, () => SelectTab(tab), AtlasAction.Choice),
                24 + i * 140, 94, 132, 42);
        }
        // Keep Tab order aligned with the controls on screen.
        foreach (var control in journalControls) control.MoveToFront();
        text.MoveToFront();
        ResultActions();

        void RememberPosition()
        {
            if (current >= 0 && (current != journal || first == 0))
                offsets[current] = text.GetVScrollBar().Value;
        }
        void EventLink(int order, string label)
        {
            text.PushColor(Teal);
            text.PushMeta(order);
            text.AddText(label);
            text.Pop();
            text.Pop();
        }
        void Highlights()
        {
            first = 0;
            status.AddThemeColorOverride("font_color", Muted);
            browse.Clear();
            status.Text = $"Подборка   ·   событий в журнале {episode.Events.Count}";
            next.Disabled = back.Disabled = index.Disabled = true;
            Title("Первые и последние события по типам и источникам");
            Line("Нажмите номер в подборке или введите любой номер события выше.");
            Line("Сверяйте команды по ключу. После приёма команды машина может ждать питания, а действие — прерваться.");
            Line("Расчёт времени ищите в записи о начале работы или передаче другому технику.\n");
            foreach (var h in report.Highlights)
            {
                EventLink(h.Order, $"№{h.Order}   ·   {Seconds(h.TimeUs)}   ·   {JournalSource(h.Kind, h.Source)}");
                Line($"   {JournalDetail(h.Kind, h.Detail)}");
            }
        }
        void BrowseJournal(int number)
        {
            var events = episode.Events;
            if (number < 1 || number > events.Count)
            {
                status.Text = $"Введите номер от 1 до {events.Count}";
                status.AddThemeColorOverride("font_color", AtlasUi.Rust);
                browse.GrabFocus();
                browse.SelectAll();
                return;
            }
            first = number;
            index.Disabled = false;
            status.AddThemeColorOverride("font_color", Muted);
            browse.Text = first.ToString();
            int end = Math.Min(first + pageSize - 1, events.Count);
            back.Disabled = first == 1;
            next.Disabled = end == events.Count;
            status.Text = $"События {first}–{end} из {events.Count}";
            text.Clear();
            for (int i = first; i <= end; i++)
            {
                var e = events[i - 1];
                if (i == first) text.PushBgcolor(AtlasUi.Warm);
                text.PushFont(AtlasUi.Bold);
                text.PushColor(i == first ? Ink : Teal);
                text.AddText($"№{i}   ·   {Seconds(e.TimeUs)}   ·   {JournalSource(e.Kind, e.Source)}" +
                    (e.Audience != null && e.Audience != e.Source ? $" → {e.Audience}" : ""));
                text.Pop();
                text.Pop();
                if (e.CommandId is long id)
                {
                    text.PushColor(Muted);
                    text.AddText($"   ·   ключ {id}");
                    text.Pop();
                }
                Line(i == first ? "     ·   Выбрано" : "");
                Line(JournalDetail(e.Kind, e.Detail));
                if (i == first)
                {
                    text.Pop();
                    if (e.Kind == "effect.hit") Line(slotNote);
                }
                foreach (var request in RequestLines(e)) Line(request);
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
                    foreach (var f in input.Feedback)
                        Line($"{(f.Kind == "ack" ? "Только доставка" : "Ответ")} · {Seconds(f.TimeUs)} · {f.Source} · {f.Detail}");
                }
                Line("");
            }
            text.ScrollToLine(0);
            text.GrabFocus();
        }
        void Find(string number)
        {
            RememberPosition();
            BrowseJournal(int.TryParse(number, out int n) ? n : 0);
        }
        browse.TextSubmitted += Find;
        go.Pressed += () => Find(browse.Text);
        back.Pressed += () => BrowseJournal(Math.Max(1, first - pageSize));
        next.Pressed += () => BrowseJournal(first + pageSize);
        index.Pressed += () => SelectTab(journal);
        void SelectTab(int i, int? eventNumber = null)
        {
            RememberPosition();
            current = i;
            foreach (var c in journalControls) c.Visible = i == journal;
            map.Visible = i == 0;
            text.Position = new(map.Visible ? 588 : 28, i == journal ? 211 : 155);
            text.Size = new(map.Visible ? 546 : 1100, i == journal ? 452 : 508);
            for (int n = 0; n < buttons.Length; n++)
                AtlasUi.Paint(buttons[n], n == i ? AtlasAction.Selected : AtlasAction.Choice);
            if (eventNumber is int number)
            {
                BrowseJournal(number);
                return;
            }
            text.Clear();
            tabs[i].Render();
            // Wrapping changes again once the scrollbar takes its share of the width.
            text.GetVScrollBar().SetDeferred(Godot.Range.PropertyName.Value, offsets[i]);
            buttons[i].GrabFocus();
        }
        text.MetaClicked += number => SelectTab(journal, number.AsInt32());
        SelectTab(0);
    }

    private const string ExecutionHint = "Сверяйте результат с доступными докладами и свежими снимками.";

    // Only the referee's goal event uses a side key as its source; actor text stays authored.
    private static string JournalSource(string kind, string source) =>
        kind == "goal" ? TeamPresentation.Name(source) : source;

    private static string JournalDetail(string kind, string detail) => kind switch
    {
        "decision" => "Программа · " + detail,
        "ack" => $"{detail}\nКвитанция подтверждает только доставку. {ExecutionHint}",
        "task-request" => $"{detail}\nКвитанция о доставке возможна, даже если запрос отклонён.",
        "accepted" => "Принято · " + detail,
        "refused" or "action-refused" => "Отказ · " + detail,
        "effect.hit" => "Попадание · " + detail,
        "effect.miss" => "Без попадания · " + detail,
        "work-start" => "Начало работы · " + detail,
        "work.interrupted" => "Работа прервана · " + detail,
        "zone.start" => "Зона действует · " + detail,
        _ => detail
    };

    private static string MechanicalText(MechanicalCommand operation, JointProfile? joint)
    {
        string part = $"«{operation.PartId}»";
        string unit = joint == null ? "" : joint.Axis == JointAxis.Yaw ? " рад" : " м";
        return operation.Action switch
        {
            MechanicalAction.Move => $"переместить {part} до {operation.Target}{unit}",
            MechanicalAction.Release => $"освободить {part}",
            MechanicalAction.Place => $"установить {part} лебёдкой",
            MechanicalAction.Cancel => $"отменить операцию с {part}",
            _ => $"операция с {part}"
        };
    }

    private static IEnumerable<string> RequestLines(Entry item)
    {
        if (item.Input is { } input && item.Decision?.Reply is { } reply)
        {
            foreach (var action in reply.Actions) yield return $"Запрос · {ActionText(action, input)}";
        }
        else if (item.Request is { } command)
            yield return $"Запрос · {command.Vehicle} · {CommandText(item, command)}";
    }

    private static string CommandText(Entry item, Command command)
    {
        // Only the first action can be attached to its decision. Later commands stand alone.
        if (item.Input is { } input && item.Decision?.Reply?.Actions is [{ Command: { } request }, ..] &&
            request.Function == command.Function)
            return RequestText(request, command.Vehicle, input);

        return command.Function == FunctionKind.Drive
            ? DriveText(command.Target, command.Ground, command.Flight)
            : DeviceCommandText(command.Function, command.Sensor, command.Remote, command.Mechanical);
    }

    private static string TaskOrderText(TaskOrder order, bool received)
    {
        string action = order.Operation switch
        {
            TaskOperation.Assign => "Поставить", TaskOperation.Amend => "Изменить",
            TaskOperation.Cancel => "Отменить", TaskOperation.Complete => "Завершить", _ => "Неизвестная операция"
        };
        return action + (received ? "" : $" задачу {order.Id} → {order.Recipient}") +
            (string.IsNullOrEmpty(order.Text) ? "" : $" · {order.Text}") +
            (order.Destination is { } point ? $" · {PositionText(point)}" : "");
    }

    private static string DriveText(Point target, GroundOrder? ground, FlightOrder? flight)
    {
        if (ground == GroundOrder.Stop) return "Остановиться";
        if (ground == GroundOrder.Off) return "Выключить привод";
        if (flight?.Launch == LaunchAction.Cancel) return "Отменить старт";
        string move = flight switch
        {
            { Launch: LaunchAction.Vertical } => "Вертикальный старт",
            { Launch: LaunchAction.Runway } => "Разбег",
            { Launch: LaunchAction.Guide } => "Старт с направляющей",
            { Launch: LaunchAction.Release } => "Отделение",
            { Launch: LaunchAction.Receive } => "Приём на носитель",
            { Mode: AirMode.Hover } => "Режим висения",
            { Mode: AirMode.Wing } => "Самолётный режим",
            _ => ground == GroundOrder.Reverse ? "Задний ход" : "Движение"
        };
        return $"{move} · {PositionText(target)}" +
            (flight is { Launch: LaunchAction.None } ? $" · Z {flight.Climb:+0.##;-0.##;0} м/с" : "");
    }

    private static string RequestText(Request request, string? vehicle, ActorView input)
    {
        if (request.Function == FunctionKind.Drive) return DriveText(request.Target, request.Ground, request.Flight);

        // Match the operator's own input, including a selected secondary machine.
        var sample = input.Self?.Vehicle == vehicle ? input.Self :
            input.Peers.FirstOrDefault(p => p.State.Vehicle == vehicle)?.State;
        if (request.Function == FunctionKind.Payload) return PayloadText(request, sample);
        return DeviceCommandText(request.Function, request.Sensor, request.Remote, request.Mechanical, sample);
    }

    private static string DeviceCommandText(FunctionKind function, SensorCommand? sensor, RemoteCommand? node,
        MechanicalCommand? operation, Telemetry? sample = null) => function switch
    {
        FunctionKind.Camera when !string.IsNullOrWhiteSpace(sensor?.Part) =>
            $"{(sensor.Enabled ? "включить" : "выключить")} датчик «{sensor.Part}»",
        FunctionKind.Controller when !string.IsNullOrWhiteSpace(node?.Part) =>
            $"{(node.Deploy ? "развернуть" : "переключиться на")} узел «{node.Part}»",
        FunctionKind.Mechanics when !string.IsNullOrWhiteSpace(operation?.PartId) && Enum.IsDefined(operation.Action) =>
            MechanicalText(operation, sample?.Mechanisms.FirstOrDefault(m => m.Part == operation.PartId)?.Joint),
        _ => FunctionProfile.Kinds.Contains(function) ? FunctionProfile.Label(function) : Device(function)
    };

    private static string PayloadText(Request request, Telemetry? sample)
    {
        string target = PositionText(request.Target) + (request.TargetZ is double z ? $"   Z {z} м" : "");

        // With several payloads the machine requires an explicit part, even for a unique load.
        var devices = sample?.Devices.Where(d => d.Function == FunctionKind.Payload &&
            (request.Part == null || d.Part == request.Part && (request.Load == null || d.Load == request.Load))).ToArray();
        var device = devices is [var only] && (request.Load == null || only.Load == request.Load) ? only : null;
        string choice = (request.Part == null ? "" : $" · {request.Part}") +
            (request.Load == null ? "" : $" · {request.Load}");
        return device switch
        {
            { Use.Mode: DeliveryMode.Drop } => $"сбросить груз{choice}",
            { Use.Mode: DeliveryMode.SingleUse } => $"применить одноразовый носитель{choice} · {target}",
            { WorkReachM: > 0 } => $"расчистить участок{choice} · {target}",
            _ => $"применить нагрузку{choice} · {target}"
        };
    }

    private static string ActionText(ActorAction a, ActorView input) => a switch
    {
        { Command: { } c } => $"{a.Vehicle ?? input.Assignment?.Vehicle} · {RequestText(c, a.Vehicle ?? input.Assignment?.Vehicle, input)}",
        { Task: { } t } => TaskOrderText(t, received: false),
        { Handover: { } h } when FunctionProfile.Kinds.Contains(h.Function) => $"{h.Vehicle} · {FunctionProfile.Label(h.Function)} → {h.Candidate}",
        { PermissionChange: { Key: not null } p } when Enum.IsDefined(p.Key.Kind) => $"{p.Key.Actor} · {Permission.Label(p.Key.Kind)} · {(p.Allow ? "разрешить" : "отозвать")}",
        { StockQuery: { } q } => $"учёт · {q.Warehouse} · {q.Scope}",
        { Stock: { Disconnect: not null } cut } => $"отключить и вернуть · {cut.Warehouse} · {cut.Id} · {cut.Item}",
        { Stock: { WithdrawReturn: not null } hold } => $"оставить на месте · {hold.Warehouse} · {hold.Id} · {hold.Item}",
        { Stock: { } o } => $"{(o.Cancel ? "отмена" : "заявка")} · {o.Warehouse} · {o.Id} · {o.Item} × {o.Quantity} → {o.Recipient}",
        { Send: { } s } => $"письмо → {s.Address} · {s.Text}",
        { Edit: { } e } => $"изменение записи {e.Id} · {e.Text}",
        { Read: { } section } => $"чтение раздела {section}",
        _ => "неизвестное действие"
    };
}
