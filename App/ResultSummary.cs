using Godot;

namespace Nrtk;

public partial class Battle
{
    private void ResultActions()
    {
        Put(new ColorRect { Color = Rule }, 24, 683, 1112, 1);
        Put(AtlasUi.ActionButton("←  К началу", () => { CloseSheet(); ShowHome(); }, AtlasUi.Paper, Teal),
            24, 700, 125, 42);
        var note = AtlasUi.Text("В подготовке видны начальные условия обеих сторон.", 15, Muted);
        if (workshop is { } panel && panel.CanChangeDefense(episode))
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
            }, AtlasUi.Pale, Ink), 520, 700, 172, 42).Name = "ChangeDefense";
        }
        else Put(note, 179, 700, 500, 42);
        Put(AtlasUi.ActionButton("Изменить подготовку", () =>
        {
            CloseSheet();
            EnterWorkshop(AtlasPage.Setup, episode);
        }, AtlasUi.Pale, Ink), 707, 700, 228, 42);
        Put(AtlasUi.ActionButton("Повторить бой", () => { CloseSheet(); Restart(); }), 950, 700, 186, 42)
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

    private void PayloadReadings(ActorReport report, GoalEvidence last)
    {
        var changes = report.Changes.Where(c => c.Vehicle == last.Vehicle &&
            c.SampleUs <= last.SampleUs && c.ReceivedUs <= last.ReceivedUs).ToArray();
        // Changes omit unchanged readings. No sample dates the actual failure.
        var first = changes.Reverse().TakeWhile(c => c.Available == false && c.Problem == last.Problem)
            .LastOrDefault() ?? last;
        var ready = changes.LastOrDefault(c => c.Available == true && c.SampleUs < first.SampleUs);

        var shade = Put(new ColorRect { Color = new("102b2aba") }, 0, 0, 1160, 760);
        var dialog = new Window
        {
            Name = "PayloadReadings", Visible = false, Borderless = true, Transient = true, Exclusive = true,
            Unresizable = true, MinSize = new(624, 484)
        };
        shade.AddChild(dialog);
        void Close()
        {
            dialog.Hide();
            shade.QueueFree();
        }
        dialog.CloseRequested += Close;
        dialog.WindowInput += e => { if (e.IsActionPressed("ui_cancel")) Close(); };
        var paper = new ColorRect { Color = AtlasUi.Paper, Size = dialog.MinSize };
        dialog.AddChild(paper);
        AtlasUi.Place(paper, AtlasUi.Text("Нагрузка   ·   полученные замеры", 26, Ink), 28, 16, 568, 42)
            .AddThemeFontOverride("font", AtlasUi.Display);
        var body = AtlasUi.Place(paper, new RichTextLabel { SelectionEnabled = true }, 28, 68, 568, 340);
        body.AddThemeFontOverride("normal_font", AtlasUi.Body);
        body.AddThemeFontSizeOverride("normal_font_size", 16);
        body.AddThemeColorOverride("default_color", Ink);
        body.AddThemeConstantOverride("line_separation", 3);
        void Reading(GoalEvidence row, string status)
        {
            body.PushColor(row.Available == true ? Teal : Red);
            body.AddText($"{Seconds(row.SampleUs!.Value)} → {Seconds(row.ReceivedUs!.Value)}   ·   {status}\n");
            body.Pop();
        }
        body.AddText($"{report.Actor}   /   {last.Vehicle}   ·   замер → получение\n");
        if (ready != null) Reading(ready, "нагрузка была доступна");
        Reading(first, "нагрузка уже недоступна");
        if (last.SampleUs != first.SampleUs) Reading(last, "последний замер · недоступна");
        body.AddText("\nВремя и причина отказа в замерах не указаны. Такой снимок возможен при временном отказе или повреждении машины либо модуля.\n\n");
        if (episode.PlayerSide == null)
            body.AddText("Для разбора этого боя выберите «Чьи сведения» → «Исследователь» → «Цели».");
        else
        {
            body.AddText("Новый бой для разбора · события могут отличаться.\n" +
                "Если доступна исходная подготовка, нажмите «Изменить подготовку» → «Исследователь» → «Открыть на паузе».\n");
            if (episode.View(report.Actor).Brief.Directive is { Author: TextAuthor.Player, ChangedUs: 0 })
                body.AddText($"На паузе выберите «{report.Actor}» и задайте указание заново.\n");
            body.AddText("После боя выберите «Исследователь» → «К итогам» → «Цели».");
        }
        var close = AtlasUi.Place(paper, AtlasUi.ActionButton("К итогам", Close), 444, 423, 152, 40);
        dialog.PopupCentered();
        close.GrabFocus();
    }

    private void ShowActorResult(ActorReport report, ActorProfile actor, RichTextLabel text)
    {
        const int left = 593, width = 541;
        Put(AtlasUi.Text($"{episode.Terrain.Name}   /   {Seconds(episode.NowUs)}", 22, Ink, true), 40, 89, 510, 35);
        var contest = report.Objective?.Contest;
        bool survival = contest?.Kind is BattleKind.Elimination or BattleKind.Endurance;
        string caption = survival ? "Карта участника   ·   последние известные позиции"
            : "Карта по сведениям выбранного участника";
        Put(AtlasUi.Text(caption, 15, Muted), 40, 123, 510, 24);
        string label = contest == null ? "РЕЗУЛЬТАТ СТОРОНЫ" : $"РЕЗУЛЬТАТ СТОРОНЫ   /   {ContestRole(contest)}";
        Put(AtlasUi.Text(label, 13, Muted, true), left, 89, width, 24);
        bool achieved = report.Outcome.Achieved;
        string result = contest != null ? (achieved ? "Победа" : "Поражение") :
            achieved ? "Цель достигнута" : "Цель не достигнута";
        var verdict = Put(AtlasUi.Text(result,
            36, achieved ? Teal : Red), left, 114, width, 54);
        verdict.AddThemeFontOverride("font", AtlasUi.Display);
        text.Position = new(left, 178);
        text.Size = new(width, 359);
        if (survival || contest?.Kind == BattleKind.Position)
            text.AddThemeConstantOverride("line_separation", 1);

        void Heading(string caption)
        {
            text.PushFont(bold);
            text.PushColor(Teal);
            text.AddText(caption + "\n");
            text.Pop();
            text.Pop();
        }
        void Condition(string label, bool? met, string value, string? readings = null)
        {
            text.PushColor(met switch { true => Ink, false => Red, null => Muted });
            text.AddText($"{label}   ·   {value}");
            text.Pop();
            if (readings != null)
            {
                text.AddText("   ");
                text.PushColor(Teal);
                text.PushMeta(readings);
                text.AddText("Замеры ›");
                text.Pop();
                text.Pop();
            }
            text.AddText("\n");
        }
        text.MetaClicked += vehicle => PayloadReadings(report, report.Evidence.First(e => e.Vehicle == vehicle.AsString()));
        void Reading(GoalEvidence e, FunctionKind function)
        {
            string stamp = contest == null ? "последний замер" : "замер";
            string when = e.SampleUs is long sample && e.ReceivedUs is long receipt ?
                $"   ·   {stamp} {Seconds(sample)}   ·   получено {Seconds(receipt)}" +
                (episode.NowUs - sample >= actor.MaxAgeUs ? "   ·   устарел" : "") : "";
            if (contest != null || e.SampleUs == null)
            {
                text.AddText($"{e.Vehicle}{when}\n{e.Detail}\n");
                return;
            }
            Heading($"{e.Vehicle}{when}");
            Condition("Положение", e.InArea, e.InArea switch
                { true => "в зоне", false => "вне зоны", null => "неизвестно, в зоне ли машина" });
            Condition(Device(function), e.Available, e.Problem ?? (e.Available switch
                { true => "функция доступна", false => "функция недоступна", null => "нет данных о готовности" }),
                function == FunctionKind.Payload && e is { Available: false, ReceivedUs: not null, Problem: "Устройство выведено из строя" }
                    ? e.Vehicle : null);
            if (function == FunctionKind.Payload)
                Condition("Заряды", e.Charges == null ? null : e.Charges > 0,
                    e.Charges is int count ? $"{count}   (минимум 1)" : "нет данных");
        }

        void LastInstruction()
        {
            if (view?.Brief is not { DirectiveRevision: > 0 } brief || brief.Directive?.Author == TextAuthor.Scenario) return;
            if (brief.Directive is not { } order)
            {
                Heading("Указание снято");
                return;
            }
            Heading($"Указание №{brief.DirectiveRevision}   ·   {Seconds(order.ChangedUs)}   ·   {order.Text}");
            ReadAnswers();
            if (AnswerFor(brief) is not { Decision.Reply: { } reply } answer)
            {
                text.AddText($"В последних {PageSize} записях ответ на эту редакцию не найден.\n");
                return;
            }
            string requests = reply.Actions.Length == 0 ? "Нет новых запросов" : $"Новых запросов — {reply.Actions.Length}";
            text.AddText($"Ответ программы в {Seconds(answer.TimeUs)}   ·   {requests}\n");
            if (!string.IsNullOrWhiteSpace(reply.Reason)) text.AddText($"«{reply.Reason}»\n");
            text.AddText($"Программа получила указание. {ExecutionHint}\n");
        }

        string hintTitle = "Что проверить в следующем бою";
        string suggestion;
        if (report.Objective is { } goal)
        {
            if (contest != null)
            {
                var known = episode.View(actor.Actor);
                void Line(string value) => text.AddText(value + "\n");
                if (workshop?.QuickDefenseResult(episode) is { } current)
                    QuickDefenseFacts(goal, report.Outcome, current, text, Heading, Line);
                else
                {
                    string reason = survival ? SurvivalVerdict(goal, report.Outcome) : report.Outcome.Reason;
                    ContestFacts(contest.Kind, reason, known.Map!.DurationUs, Heading, Line);
                }
                if (survival)
                {
                    Line("Значок машины на карте не подтверждает, что она уцелела.");
                    if (episode.PlayerSide == null)
                        Line("«К карте» → «Исследователь» → «К итогам» → «Журнал».");
                    else
                    {
                        Line("Журнал участника показывает только его сведения и решения.");
                        Heading("Новый бой для разбора   ·   события могут отличаться");
                        Line("«Изменить подготовку» → «Исследователь» → «Открыть на паузе». После боя — «К итогам» → «Журнал».");
                    }
                }
                CaptureTimeline(contest.Kind, actor.Actor, Heading, Line);
                if (report.Evidence.Length == 0)
                {
                    Heading("\nПоследний полученный снимок");
                    text.AddText(LastContestSample(known) + "\n");
                }
                suggestion = ContestRetry(contest.Kind, contest.Attacking);
            }
            else
            {
                text.AddText(GoalCondition(goal.Function) + "\n");
                text.AddText($"Игра проверила цель по состоянию на финише ({Seconds(episode.NowUs)}). Ниже — только сведения участника.\n");
                suggestion = ActorExperiment(report, actor, goal);
            }
            if (contest != null && report.Evidence.Length > 0)
                Heading("\nСостояние на момент последнего замера");
            foreach (var e in report.Evidence) Reading(e, goal.Function);
            LastInstruction();
            if (report.Changes.Length > 0)
            {
                Heading("\nИзменения   ·   замер → получение");
                foreach (var e in report.Changes)
                {
                    text.PushColor(Muted);
                    text.AddText(e.SampleUs is long sample && e.ReceivedUs is long receipt
                        ? $"{Seconds(sample)} → {Seconds(receipt)}   " : "Время неизвестно   ");
                    text.Pop();
                    text.AddText($"{e.Vehicle} · {e.Detail}\n");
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
                ? "В меню «Чьи сведения» выберите другого участника своей стороны. Если ему известна цель, сравните её условия с последним замером."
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
        if (!survival)
            text.AddText("\n" + (episode.PlayerSide != null
                ? "Журнал участника доступен на карте."
                : "Для общего разбора выберите на карте «Исследователь»."));
        text.AddText($"\n{episode.RunDescription}");
        Put(new ColorRect { Color = new("f6e6c7") }, left, 552, width, 106);
        Put(new ColorRect { Color = new("bb7b1e") }, left, 552, 3, 106);
        Put(AtlasUi.Text(hintTitle, 16, new("784511"), true), left + 15, 560, width - 30, 25);
        var hint = AtlasUi.Text(suggestion, 16, new("784511"));
        hint.ClipText = true;
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        hint.AddThemeConstantOverride("line_spacing", 0);
        Put(hint, left + 15, 585, width - 30, 64);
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
