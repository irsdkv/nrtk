using Godot;

namespace Nrtk;

public partial class Battle
{
    private void ResultActions()
    {
        Put(new ColorRect { Color = Rule }, 24, 683, 1112, 1);
        Put(AtlasUi.ActionButton("←  К началу", () => { CloseSheet(); ShowHome(); }, AtlasAction.Link),
            24, 700, 125, 42);
        var note = AtlasUi.Text("В подготовке видны начальные условия обеих сторон.", 15, Muted);
        if (workshop is { } panel && panel.IsQuickDefense(episode))
        {
            note.ClipText = true;
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            Put(note, 179, 696, 318, 50);
            Put(AtlasUi.ActionButton("Изменить состав", () =>
            {
                CloseSheet();
                EnterWorkshop(AtlasPage.Modes);
                var completed = panel.QuickDefenseResult(episode);
                panel.ChangeDefense(episode.Scenario, ShowResults, next =>
                {
                    if (episode == next) previousDefense = completed;
                });
            }, AtlasAction.Secondary), 520, 700, 172, 42).Name = "ChangeDefense";
        }
        else Put(note, 179, 700, 500, 42);
        Put(AtlasUi.ActionButton("Изменить подготовку", () =>
        {
            CloseSheet();
            EnterWorkshop(AtlasPage.Setup, episode);
        }, AtlasAction.Secondary), 707, 700, 228, 42);
        Put(AtlasUi.ActionButton("Повторить бой", () => { CloseSheet(); Restart(); }, AtlasAction.Primary), 950, 700, 186, 42)
            .TooltipText = "Начать на паузе с исходными условиями. Внешние программы нужно подключить заново.";
    }

    private static string GoalCondition(FunctionKind function) => "В зоне нужна машина " + (function switch
    {
        FunctionKind.Drive => "с работающим приводом.",
        FunctionKind.Camera => "с работающим датчиком.",
        FunctionKind.Payload => "с доступной нагрузкой и хотя бы одним зарядом.",
        FunctionKind.Controller => "с работающим контроллером.",
        FunctionKind.Radio => "с доступной связью.",
        _ => throw new ArgumentOutOfRangeException(nameof(function))
    });

    private static string Experiment(FunctionKind function, bool achieved, bool outside, bool empty)
    {
        if (achieved) return "Измените только стартовую позицию и проверьте, сохранится ли успех.";
        if (outside) return "Приблизьте старт к зоне цели и сравните положение машины в конце боя.";
        if (function == FunctionKind.Payload && empty)
            return "Измените начальный запас зарядов и сравните остаток в зоне цели.";
        return $"Измените длительность боя. Сравните, доступна ли в зоне функция «{Device(function)}» к новому сроку.";
    }

    private string ActorExperiment(ActorReport report, ActorProfile actor, GoalBrief goal)
    {
        if (report.Evidence.All(e => e.SampleUs == null))
            return "Проверьте доступ к телеметрии. Удастся ли при повторе получить снимок до конца боя?";
        bool outside = report.Evidence.All(e => e.InArea == false);
        if (!report.Outcome.Achieved && goal.Function == FunctionKind.Payload &&
            actor.Program == ProgramSpec.Reference &&
            report.Evidence is [{ InArea: true, Available: false } last] && last.Vehicle == actor.Vehicle)
        {
            var known = episode.View(actor.Actor);
            bool drive = ControlsFunction(known, last.Vehicle, FunctionKind.Drive);
            if (last.Charges == 0 && ControlsFunction(known, last.Vehicle, FunctionKind.Payload) &&
                report.Changes.Any(e => e.Vehicle == last.Vehicle && e.SampleUs < last.SampleUs && e.Charges > 0))
            {
                string route = drive && known.Brief.Directive != null ? "снова задайте тот же маршрут, " : "";
                return $"Во «Вводных» {route}добавьте «Без воздействия» и нажмите «Дать указание». Сравните запас зарядов и готовность нагрузки.";
            }
            if (last.Charges > 0 && drive)
                return "Задайте другую точку в зоне, повторите остальные указания и нажмите «Дать указание». Сравните готовность нагрузки на двух маршрутах.";
        }
        return Experiment(goal.Function, report.Outcome.Achieved, outside, report.Evidence.Any(e => e.Charges == 0));
    }

    private void ResultDetails(string title, Action<RichTextLabel> fill)
    {
        var opener = GetViewport().GuiGetFocusOwner();
        var shade = Put(new ColorRect { Color = new("102b2aba") }, 0, 0, 1160, 760);
        var dialog = new Window
        {
            Name = "ResultDetails", Visible = false, Borderless = true, Transient = true, Exclusive = true,
            Unresizable = true, MinSize = new(672, 590)
        };
        shade.AddChild(dialog);
        void Close()
        {
            dialog.Hide();
            shade.QueueFree();
            opener?.GrabFocus();
        }
        dialog.CloseRequested += Close;
        dialog.WindowInput += e => { if (e.IsActionPressed("ui_cancel")) Close(); };
        var paper = new ColorRect { Color = AtlasUi.Paper, Size = dialog.MinSize };
        dialog.AddChild(paper);
        AtlasUi.Place(paper, AtlasUi.Heading(title, 27), 28, 16, 616, 42);
        var body = AtlasUi.Place(paper, new RichTextLabel { SelectionEnabled = true, FocusMode = FocusModeEnum.All },
            28, 68, 616, 440);
        body.AddThemeFontOverride("normal_font", AtlasUi.Body);
        body.AddThemeFontSizeOverride("normal_font_size", 16);
        body.AddThemeColorOverride("default_color", Ink);
        body.AddThemeConstantOverride("line_separation", 1);
        fill(body);
        var close = AtlasUi.Place(paper, AtlasUi.ActionButton("К итогам", Close, AtlasAction.Primary), 492, 526, 152, 42);
        AtlasUi.PopupDialog(this, dialog, close);
    }

    private void ActorReadings(ActorReport report, RichTextLabel body)
    {
        body.AddText($"{report.Actor}   /   замер → получение\n");
        void Sample(GoalEvidence row)
        {
            if (row.SampleUs is not long at || row.ReceivedUs is not long received)
            {
                body.AddText($"{row.Vehicle}   ·   {row.Detail}\n");
                return;
            }
            body.PushColor(row.Available switch { true => Teal, false => Red, _ => Muted });
            body.AddText($"{Seconds(at)} → {Seconds(received)}   ·   {row.Vehicle}   ·   {row.Detail}\n");
            body.Pop();
        }
        if (report.Changes.Length > 0)
        {
            body.AddText("\nПоследние изменения по цели в порядке получения\n");
            foreach (var row in report.Changes) Sample(row);
        }
        body.AddText("\nПоследние замеры по машинам · на финише состояние могло измениться\n");
        foreach (var row in report.Evidence) Sample(row);
        if (report.Objective?.Function == FunctionKind.Payload &&
            report.Evidence.Any(e => e.Problem == "Устройство выведено из строя"))
            body.AddText("\nНа снимке устройство уже не работало. Точное время и причина неизвестны. Возможны временный отказ, повреждение машины или самого модуля.\n");
        body.AddText("\n");
        string section = report.Objective?.Contest?.Kind == BattleKind.Endurance ? "Журнал" : "Цели";
        if (episode.PlayerSide == null)
            body.AddText($"Для разбора этого боя выберите «Исследователь» → «{section}».");
        else
        {
            body.AddText("Новый бой для разбора · события могут отличаться.\n" +
                "Если доступна исходная подготовка, нажмите «Изменить подготовку» → «Исследователь» → «Открыть на паузе».\n");
            if (episode.View(report.Actor).Brief.Directive is { Author: TextAuthor.Player, ChangedUs: 0 })
                body.AddText($"На паузе выберите «{report.Actor}» и задайте указание заново.\n");
            body.AddText($"После боя выберите «Исследователь» → «К итогам» → «{section}».");
        }
    }

    private void ShowActorResult(ActorReport report, ActorProfile actor, RichTextLabel text, bool hasPositions)
    {
        const int left = 565, width = 567;
        Put(AtlasUi.Heading(episode.Terrain.Name, 24), 28, 88, 254, 40);
        if (roles.ItemCount == 1)
        {
            var roleName = Put(AtlasUi.Text(roles.GetItemText(role), 15, Ink, true), 286, 88, 245, 40);
            roleName.HorizontalAlignment = HorizontalAlignment.Right;
            roleName.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            roleName.MouseFilter = MouseFilterEnum.Pass;
            roleName.TooltipText = roleName.Text;
        }
        var contest = report.Objective?.Contest;
        bool survival = contest?.Kind is BattleKind.Elimination or BattleKind.Endurance;
        string caption = !hasPositions ? "Нет позиций своих машин по телеметрии участника."
            : survival ? "Последние известные позиции. Значок не подтверждает, что машина уцелела."
            : "Последние известные позиции по сведениям участника";
        var mapCaption = Put(AtlasUi.Text(caption, 14, Muted), 28, 127, 503, 38);
        mapCaption.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        string mode = report.Objective == null ? "Результат стороны" : Workshop.BattleTitle(contest?.Kind);
        if (contest != null) mode += $"   /   {ContestRole(contest)}";
        var label = Put(AtlasUi.Text($"{TeamPresentation.Name(report.Outcome.Side)}   /   {mode}".ToUpperInvariant(), 14, Muted, true), left, 84, width, 26);
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        label.MouseFilter = MouseFilterEnum.Pass;
        label.TooltipText = label.Text;
        bool achieved = report.Outcome.Achieved;
        string result = contest != null ? (achieved ? "Победа" : "Поражение") :
            achieved ? "Цель достигнута" : "Цель не достигнута";
        var verdict = Put(AtlasUi.Heading(result, 37), left, 106, width, 54);
        verdict.AddThemeColorOverride("font_color", achieved ? Teal : Red);

        bool readings = report.Evidence.Any(e => e.SampleUs != null && e.ReceivedUs != null);
        bool costs = contest?.Kind == BattleKind.Endurance && episode.PlayerScore != null;
        text.Position = new(left, 173);
        text.Size = new(width, readings || costs ? 353 : 391);
        text.AddThemeConstantOverride("line_separation", 2);
        if (costs || readings) Put(new ColorRect { Color = Rule }, left, 529, width, 1);
        if (costs)
            Put(AtlasUi.ActionButton("Как считали  ›", () => ResultDetails("Смета и потери", body =>
                body.AddText("Смета отражает стоимость состава на старте. В неё входят заряды и топливо.\n\n" +
                    "Потери показывают стоимость деталей, которые впервые вывел из строя противник. Каждую деталь учитывают один раз. " +
                    "Ремонт и замена не отменяют потерю. Расход топлива и зарядов в потери не входит. Людей и их труд в кредитах не оценивают.\n\n" +
                    "Стоимость потерь не влияет на победу.")), AtlasAction.Link), left, 532, 132, 38);
        if (readings)
            Put(AtlasUi.ActionButton("Замеры  ›", () => ResultDetails("Замеры участника",
                body => ActorReadings(report, body)), AtlasAction.Link), left + width - 110, 532, 110, 38);

        void Line(string value) => text.AddText(value + "\n");
        void Heading(string caption)
        {
            text.PushFont(AtlasUi.Bold);
            text.PushColor(Ink);
            Line(caption);
            text.Pop();
            text.Pop();
        }
        void Note(string caption)
        {
            text.PushColor(Muted);
            text.PushFontSize(15);
            Line(caption);
            text.Pop();
            text.Pop();
        }
        void Condition(string label, bool? met, string value)
        {
            text.AddText(label + "\t");
            text.PushColor(met switch { true => Teal, false => Red, null => Muted });
            text.PushFont(AtlasUi.Bold);
            Line(value);
            text.Pop();
            text.Pop();
        }
        void Reading(GoalEvidence e, FunctionKind function)
        {
            if (e.SampleUs is not long sample || e.ReceivedUs is not long receipt)
            {
                Line($"{e.Vehicle}   ·   {e.Detail}");
                return;
            }
            bool old = episode.NowUs - sample >= actor.MaxAgeUs;
            Note($"{e.Vehicle}   ·   замер {Seconds(sample)}   ·   получен {Seconds(receipt)}" + (old ? "   ·   устарел" : ""));
            if (contest != null)
            {
                Line(function == FunctionKind.Drive && e is { InArea: true, Available: true }
                    ? "В зоне   ·   привод работал" : e.Detail);
                if (old) Note("По этому замеру нельзя судить о состоянии машины на финише.");
                return;
            }
            text.TabStops = [250];
            Condition("Положение", e.InArea, e.InArea switch
                { true => "В зоне", false => "Вне зоны", null => "Неизвестно, в зоне ли машина" });
            Condition(Device(function), e.Available, e.Problem ?? (e.Available switch
                { true => "Функция доступна", false => "Функция недоступна", null => "Нет данных о готовности" }));
            if (function == FunctionKind.Payload)
                Condition("Заряды", e.Charges == null ? null : e.Charges > 0,
                    e.Charges is int count ? $"{count}   ·   минимум 1" : "Нет данных");
            if (e.Problem == "Устройство выведено из строя") Note("Замер не показывает, когда и почему произошёл отказ.");
        }

        void LastInstruction()
        {
            var participant = episode.View(actor.Actor);
            if (participant.Brief is not { DirectiveRevision: > 0 } brief || brief.Directive?.Author == TextAuthor.Scenario) return;
            if (brief.Directive is not { } order)
            {
                Heading("Указание снято");
                return;
            }
            Heading($"\nУказание №{brief.DirectiveRevision}   ·   {Seconds(order.ChangedUs)}   ·   {order.Text}");
            var precedingReport = participant.Inbox.LastOrDefault(mail =>
                mail.Forwarded != null && mail.ReceivedUs <= order.ChangedUs);
            if (precedingReport?.Forwarded is { } mark)
            {
                Line($"Перед указанием доставлен доклад «{precedingReport.Sender}»: замер {Seconds(mark.SampleUs)} → получен {Seconds(precedingReport.ReceivedUs)}.");
            }
            var events = episode.EventsFor(actor.Actor);
            Entry? answer = answered?.Input is { } cached && cached.Actor == actor.Actor &&
                cached.Brief.DirectiveRevision == brief.DirectiveRevision && cached.Brief.Directive == brief.Directive
                ? answered : null;
            for (int i = events.Count - 1; answer == null && i >= Math.Max(0, events.Count - PageSize); i--)
            {
                var entry = events[i];
                if (entry is not { Kind: "decision", Decision.Reply: not null, Input: { } input } ||
                    input.Actor != actor.Actor || input.Brief.DirectiveRevision != brief.DirectiveRevision ||
                    input.Brief.Directive != brief.Directive) continue;
                answer = entry;
                break;
            }
            if (answer is not { Decision.Reply: { } reply })
            {
                text.AddText($"В последних {PageSize} записях ответ на эту редакцию не найден.\n");
                return;
            }
            string requests = reply.Actions.Length == 0 ? "Нет новых запросов" : $"Новых запросов — {reply.Actions.Length}";
            text.AddText($"Ответ программы в {Seconds(answer.TimeUs)}   ·   {requests}\n");
            if (!string.IsNullOrWhiteSpace(reply.Reason)) text.AddText($"«{reply.Reason}»\n");
            Note($"Программа получила указание. {ExecutionHint}");
        }

        string hintTitle = "Что проверить в следующем бою";
        string suggestion;
        if (report.Objective is { } goal)
        {
            var current = workshop?.QuickDefenseResult(episode);
            if (contest != null)
            {
                var known = episode.View(actor.Actor);
                string reason = survival ? SurvivalVerdict(goal, report.Outcome) : $"Судья   ·   {report.Outcome.Reason}";
                if (current?.Won == true)
                    reason = $"Судья   ·   Уцелела хотя бы одна защищаемая платформа. Атака не удержала круг {contest.CaptureSeconds} с подряд без защитников.";
                Heading(reason);
                text.PushColor(Teal);
                CaptureTimeline(contest.Kind, actor.Actor, Note, Line);
                text.Pop();
                if (costs)
                    DefenseFigures(text, current, known.Map!.DurationUs, Heading, Line);
                else
                    Line($"Время боя   ·   {Seconds(episode.NowUs)} из {Seconds(known.Map!.DurationUs)}");
                if (report.Evidence.Length == 0)
                {
                    Heading("\nПоследний полученный снимок");
                    Line(LastContestSample(known));
                }
                suggestion = current == null ? DebriefSuggestion(report, actor, current, null)
                    : $"Нажмите «Изменить состав». В пределах {current.Limit} кр. замените одну машину и сравните время сопротивления и потери техники.";
            }
            else
            {
                Heading($"Судья проверил цель на финише в {Seconds(episode.NowUs)}");
                Line(GoalCondition(goal.Function));
                suggestion = ActorExperiment(report, actor, goal);
            }
            if (report.Evidence.Length > 0)
                Heading($"\n{Organization.RoleName(actor.Role)} «{report.Actor}»   /   последние сведения");
            foreach (var e in report.Evidence) Reading(e, goal.Function);
            LastInstruction();
            if (current != null)
            {
                Heading("\nСостав обороны по стартовым местам");
                if (previousDefense is { } previous)
                {
                    Line($"Сейчас   ·   {current.Models}");
                    Line($"Ранее   ·   {previous.Models}");
                }
                else Line(string.Join(" · ", current.Roster.Select(r => $"{r.Vehicle} — {r.Model}")));
                Line("В круге на земле нужен рабочий привод. Оружие не требуется.");
            }
            if (survival && !readings)
            {
                if (episode.PlayerSide == null) Line("Для разбора выберите «Исследователь» → «Журнал».");
                else
                {
                    Line("Журнал участника показывает только его сведения и решения.");
                    Heading("Новый бой для разбора   ·   события могут отличаться");
                    Line("Если доступна исходная подготовка, нажмите «Изменить подготовку» → «Исследователь» → «Открыть на паузе». После боя — «К итогам» → «Журнал».");
                }
            }
        }
        else if (actor.Role == ActorRole.Supply && episode.Scenario.Contest == null)
        {
            text.AddText($"Это итог стороны. Условия цели участнику «{report.Actor}» неизвестны.\n");
            var stock = episode.View(actor.Actor).Stock;
            var recent = stock.Requests.Where(r => r.Author == actor.Actor)
                .OrderByDescending(r => r.ChangedUs).Take(2).ToArray();
            Heading("\nСвои заявки   ·   последние известные изменения");
            if (recent.Length == 0) text.AddText("Нет сведений о состоянии своих заявок.\n");
            foreach (var r in recent)
            {
                var order = r.Order;
                var kind = stock.Balances.First(b => b.Item.Id == order.Item).Item.Kind;
                string work = r.Service?.WorkId ?? order.WorkId ?? order.Item;
                text.AddText($"{At(r.ChangedUs)}   ·   {work}   ·   {r.StageLabel(kind)}\n");
                text.AddText($"{order.Warehouse}   ·   заявка «{order.Id}»\n");
                if (r.RepairSerial != null) text.AddText($"Экземпляр для ремонта   ·   {r.RepairSerial}\n");
            }
            text.AddText("\nПо данным склада нельзя подтвердить готовность машины на финише. Подробности заявок — «К карте» → «Резерв».\n");
            LastInstruction();
            hintTitle = "Как проверить цель стороны";
            suggestion = perspectives.Any(p => p?.Side == actor.Side && p.Actor != actor.Actor)
                ? "В списке над картой выберите другого участника своей стороны. Если ему известна цель, сравните её условия с последним замером."
                : "При подготовке нового боя выберите режим исследователя. Сравните результат стороны с данными склада.";
        }
        else
        {
            text.AddText($"Условия цели участнику «{report.Actor}» неизвестны.\n");
            if (episode.Scenario.Contest?.Kind == BattleKind.Endurance)
                ContestFacts(BattleKind.Endurance, report.Outcome.Reason, episode.View(actor.Actor).Map!.DurationUs,
                    Heading, s => text.AddText(s + "\n"));
            else text.AddText(report.Outcome.Reason + ".\n");
            LastInstruction();
            suggestion = "В подготовке выберите режим исследователя. Сравните общие итоги со сведениями участника.";
        }
        if (!survival || readings)
            text.AddText("\n" + (episode.PlayerSide != null
                ? "На карте доступен журнал участника с его сведениями и решениями."
                : "Для общего разбора выберите «Исследователь»."));
        Note($"\n{episode.RunDescription}");
        Put(new ColorRect { Color = AtlasUi.Warm }, left, 578, width, 90);
        Put(new ColorRect { Color = AtlasUi.Gold }, left, 578, 3, 90);
        Put(AtlasUi.Text(hintTitle, 16, Ink, true), left + 16, 582, width - 32, 22);
        var hint = AtlasUi.Text(suggestion, 15, Ink);
        hint.ClipText = true;
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        hint.AddThemeConstantOverride("line_spacing", 0);
        Put(hint, left + 16, 604, width - 32, 60);
    }
}

public partial class Workshop
{
    internal bool HasPlayedBuilds(Episode played) => played.MatchesBuilds(new(supplied.Format, ReadyBuilds));

    internal void LoadPlayedPlan(Scenario original)
    {
        var copy = Scenario.Read<Scenario>(Scenario.Write(original));
        for (int i = 0; i < copy.Actors.Length; i++)
            copy.Actors[i] = copy.Actors[i] with { OpponentFileSha256 = null };
        LoadPlan(new("Повтор боя", copy));
        if (copy.Actors.Any(a => a.Program.External))
            Alert("Исходные условия боя. Для запуска заново выберите и подтвердите внешние программы.");
    }
}
