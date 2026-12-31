using Godot;

namespace Nrtk;

public partial class Battle
{
    private TextureRect hudPortrait = null!;
    private MapDrawing? hudDrawing;
    private Label hudModel = null!, hudEquipment = null!, hudSource = null!, hudResources = null!;
    private RichTextLabel hudFeedback = null!;
    private Button hudPrimary = null!, hudDetails = null!;
    private float? hudObjectiveProgress;
    private bool hudObjectiveAttack;

    private static string HudClock(long us) => AtlasUi.ElapsedClock(us - us % 1_000_000);
    private string HudAge(long sampleUs)
    {
        long age = Math.Max(0, episode.NowUs - sampleUs);
        return age < 60_000_000 ? $"{age / 100_000 / 10m:0.#} с" : HudClock(age);
    }

    private void SetupHudSummary()
    {
        Label Caption(string name, int x, int y, int width, int height, int size = 13, bool strong = false)
        {
            var label = AtlasUi.Place(this, AtlasUi.Text("", size, Ink, strong), x, y, width, height);
            label.Name = name;
            label.ClipText = true;
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            return label;
        }
        hudPortrait = AtlasUi.Place(this, new TextureRect
        {
            Name = "HudPortrait", ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps, MouseFilter = MouseFilterEnum.Ignore
        }, 832, 298, 80, 70);
        hudModel = Caption("HudModel", 924, 338, 220, 36, 14);
        hudModel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        hudResources = Caption("HudResources", 0, 0, 368, 18, 13, true);
        hudEquipment = Caption("HudEquipment", 832, 428, 312, 20, 12);
        hudSource = Caption("HudSource", 842, 454, 292, 41, 12);
        hudSource.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        hudSource.AddThemeColorOverride("font_color", Muted);
        hudFeedback = AtlasUi.Place(this, new RichTextLabel
        {
            Name = "HudFeedback", SelectionEnabled = true, AutowrapMode = TextServer.AutowrapMode.WordSmart
        }, 832, 508, 312, 76);
        hudFeedback.AddThemeFontOverride("normal_font", AtlasUi.Body);
        hudFeedback.AddThemeFontOverride("bold_font", AtlasUi.Bold);
        hudFeedback.AddThemeFontSizeOverride("normal_font_size", 14);
        hudFeedback.AddThemeColorOverride("default_color", Ink);
        hudFeedback.AddThemeConstantOverride("line_separation", 2);
        StyleTextSelection(hudFeedback);
        hudPrimary = MakeButton("", 832, 610, 312, 42, RunHudPrimary);
        hudPrimary.Name = "HudPrimary";
        hudPrimary.ClipText = true;
        hudPrimary.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        Paint(hudPrimary, Teal, AtlasUi.White);
        hudDetails = MakeButton("Детали", 0, 0, 60, 26, () => ShowPage(Page.Card));
        hudDetails.Name = "HudDetails";
        hudDetails.AddThemeFontSizeOverride("font_size", 12);
        Paint(hudDetails, AtlasUi.Pale, Ink);
        hudModel.AddThemeFontSizeOverride("font_size", 14);
        hudEquipment.AddThemeFontSizeOverride("font_size", 13);
        hudResources.AddThemeFontSizeOverride("font_size", 13);
        hudPrimary.AddThemeFontSizeOverride("font_size", 13);
        hudSource.AutowrapMode = TextServer.AutowrapMode.Off;
        hudFeedback.AddThemeFontSizeOverride("normal_font_size", 13);
        TreeExiting += () => hudPortrait.Texture?.Dispose();
        SetupMapInstructions();
        SetupHudGoal();
    }

    private void LayoutHudSummary()
    {
        if (hudPrimary == null) return;
        foreach (var control in new Control[] { hudPortrait, hudModel, hudEquipment, hudResources,
                     hudSource, hudFeedback, hudPrimary, hudDetails })
            control.Visible = !deskExpanded;
        hudGoalTask.Visible = !deskExpanded;
    }

    private MapDrawing? HudDrawing(VehicleRow row) => view != null
        ? episode.KnownMapDrawing(view.Actor, row.Vehicle) : episode.ResearchMapDrawing(row.Vehicle);

    private void UpdateHudPortrait(MapDrawing? drawing)
    {
        if (ReferenceEquals(drawing, hudDrawing)) return;
        var old = hudPortrait.Texture;
        hudPortrait.Texture = null;
        old?.Dispose();
        hudDrawing = drawing;
        if (drawing == null) return;
        using var frame = MapSprite.Render(drawing);
        frame.Body.GenerateMipmaps();
        hudPortrait.Texture = ImageTexture.CreateFromImage(frame.Body);
    }

    private GoalBrief? HudGoal => view?.Objective ?? (view == null && roster.Length > 0
        ? episode.ResearchSide(Selected.Side).Objective : null);

    private string MovementSummary(VehicleRow row)
    {
        if (!row.Known) return "Нет данных";
        if (row.Station) return "Станция";
        if ((row.World?.Ground ?? row.Sample?.Ground) == GroundOrder.Off) return "Выключено";
        if (row.Drive == false) return "Недоступно";
        if (row.Position is { } position && (row.World != null || row.CurrentFix) && HudGoal is { } goal &&
            goal.Side == row.Side && goal.Contest?.Kind != BattleKind.Elimination &&
            position.DistanceTo(goal.Center) + (row.Sample?.ErrorM ?? 0) <= goal.RadiusM)
            return "В зоне цели";
        return (row.World?.Ground ?? row.Sample?.Ground) switch
        {
            GroundOrder.Go => "Режим вперёд", GroundOrder.Reverse => "Режим назад", GroundOrder.Stop => "Режим стоп",
            _ when (row.World?.Flight ?? row.Sample?.Flight) is { Landed: true } => "На земле",
            _ when (row.World?.Flight ?? row.Sample?.Flight) != null => "Режим полёта",
            _ => "Доступно"
        };
    }

    private static string EquipmentName(VehicleRow row, MapDrawing? drawing)
    {
        var device = row.Sample?.Devices.FirstOrDefault(d => d.Function == FunctionKind.Payload);
        var part = drawing?.Parts.FirstOrDefault(p => device != null ? p.Id == device.Part :
            p.Functions.Contains(FunctionKind.Payload));
        return part?.Name switch
        {
            "Точечная" => "Точечное орудие", "Площадная" => "Площадное орудие",
            { } name => name,
            _ => device?.Load ?? (row.HasPayload == false ? "Без орудия" : "Оснащение неизвестно")
        };
    }

    private void RefreshHudSummary()
    {
        if (hudPrimary == null) return;
        var row = roster.ElementAtOrDefault(selected);
        var drawing = row == null ? null : HudDrawing(row);
        UpdateHudPortrait(drawing);
        bool stale = row?.Sample is { } sample && (Stale(sample.SampleUs) || !row.Access);
        string modelScope = drawing == null ? "Модель появится после первого полученного снимка." : view == null
            ? MapSprite.Caption(drawing) + "\nИзвестный состав модели." :
                MapSprite.Caption(drawing) + "\nИсходный известный состав.\nИсправность и изменения — по донесениям.";
        hudModel.Text = EquipmentGuide.LiveUse(drawing, compact: true);
        hudModel.TooltipText = modelScope;
        hudPortrait.TooltipText = modelScope;
        if (row?.Known == true)
        {
            var vitals = Vitals(row);
            string state = vitals.StructureKnown || vitals.Faults.Length > 0 ? VitalsSummary(row) :
                MovementSummary(row) + " · " + EquipmentName(row, drawing);
            hudEquipment.Text = (stale ? "Было: " : "") + state;
            hudResources.Text = (stale ? "Было: " : "") + vitals.Resources;
            hudEquipment.TooltipText = state + "\nПричины и состояние узлов — в «Деталях».";
            hudResources.TooltipText = vitals.Resources + "\nРесурсы относятся к тому же указанному снимку.";
            hudEquipment.AddThemeColorOverride("font_color", stale ? Muted : vitals.Faults.Length > 0 ? Red : Ink);
            hudResources.AddThemeColorOverride("font_color", stale ? Muted : vitals.EmptyAmmo || vitals.EmptyEnergy ? Red : Ink);
        }
        hudSource.Text = row?.World != null ? $"Состояние на {HudClock(episode.NowUs)}" : row?.Sample is { } reading
            ? $"Замер {HudAge(reading.SampleUs)} назад" + (stale ? " · устарел" : "") + (!row.Access ? " · нет новых данных" : "")
            : row?.Access == false ? "Нет новых донесений" : "Ждём первое донесение";
        hudSource.TooltipText = row?.Sample is { } exact && row.ReceivedUs is { } at
            ? $"Замер {HudClock(exact.SampleUs)} · получен {HudClock(at)}\n" +
                (stale ? "Все показания относятся к прошлому снимку; нынешнее состояние неизвестно." : "Показания из полученного снимка машины.")
            : hudSource.Text;
        if (row?.World != null && view == null && episode.PlayerSide == null)
        {
            hudSource.Text = ResearchDetectionLabel(row.Vehicle);
            hudSource.TooltipText = $"Состояние на {HudClock(episode.NowUs)}\n" + hudSource.Text;
        }
        hudSource.AddThemeColorOverride("font_color", stale || row?.Access == false ? Red : Muted);
        string recipientHint = view == null ? "Для указаний выберите участника в «Чьи сведения»." :
            $"Смотрим «{row?.Vehicle ?? "машина не выбрана"}». Обычный вход в указания — для «{view.Actor}»; существующий черновик сохраняет своего адресата.";
        hudPrimary.Text = episode.Finished ? "Разобрать результат  ›" : view == null ?
            row == null ? "Участники и программы…" : "Оснащение и диагностика…" :
            perspectives[role]!.Program.AcceptsText ? "Открыть указание" : "Исходные вводные";
        hudPrimary.TooltipText = episode.Finished ? "Цели, известные причины и результат боя" : recipientHint;
        hudFeedback.Clear(); hudFeedback.TooltipText = "";
        WriteHudFeedback(row);
        ApplyHudReadingLayout(row);
        RefreshHudGoal(row);
        hudGoalTask.Text = "По задаче  ›";
        UpdateRouteChoice();
        if (!episode.Finished && routeChoice == null && !CanHudRoute(row) &&
            row != null && HudActorView(row, out bool initial) is int target && target >= 0)
        {
            string actor = perspectives[target]!.Actor;
            hudPrimary.Text = initial ? $"Исходный оператор · {actor}  ›" : $"Сведения · {actor}  ›";
            hudPrimary.TooltipText = (initial ? "Открыть сведения исходного оператора по подготовке. Это не подтверждает нынешние права управления." :
                "Открыть сведения участника, указанного в доступном назначении управления.") +
                " Смена представления явная; сохранённый черновик не меняет адресата.";
        }
        bool meaningful = routeChoice != null || episode.Finished || view != null &&
            (view.Brief.Directive != null || FreshHudReport() != null);
        hudFeedback.Visible = !deskExpanded && meaningful;
        LayoutBattleShell();
    }

    private int HudActorView(VehicleRow row, out bool initial)
    {
        initial = false;
        if (view == null) return -1;
        int known = row.Operator == null ? -1 : Array.FindIndex(perspectives, p => p != null && p.Actor == row.Operator && p.Actor != view.Actor);
        if (known >= 0) return known;
        if (row.Operator == view.Actor || view.Assignment?.Vehicle == row.Vehicle) return -1;
        initial = true;
        return Array.FindIndex(perspectives, p => p != null && p.Actor != view.Actor && p.Vehicle == row.Vehicle);
    }

    private void HudMachineDetails(VehicleRow row)
    {
        if (!row.Known) return;
        var drawing = HudDrawing(row);
        if (drawing != null)
        {
            Line(view == null ? "Модель и назначение" : "Исходная известная модель", Teal, true);
            Line(EquipmentGuide.LiveUse(drawing));
        }
        var vitals = Vitals(row);
        Line(view == null ? "Состояние узлов" : "Узлы по полученному снимку", Teal, true);
        Line(vitals.Summary, vitals.Faults.Length > 0 ? Red : Ink);
        foreach (var fault in vitals.Faults) Line(fault.Detail);
        if (view == null && episode.PlayerSide == null) Line(ResearchDetectionDetail(row.Vehicle), Muted);
    }

    private void ApplyHudReadingLayout(VehicleRow? row)
    {
        bool shown = !deskExpanded, known = row?.Known == true;
        hudPortrait.Visible = shown && hudPortrait.Texture != null;
        hudModel.Visible = shown;
        hudEquipment.Visible = shown && known;
        hudResources.Visible = shown && known;
        hudSource.Visible = shown && (known || row?.AnnouncedStart != null);
        hudDetails.Visible = shown;
        if (known || row == null) return;
        var stored = view?.Stock.Balances.FirstOrDefault(b => b.Item.Kind == StockKind.Equipment && b.Item.Id == row.Vehicle && b.Stored > 0);
        if (row.AnnouncedStart is { } start)
        {
            hudModel.Text = $"Исходное размещение 00:00 · {PositionText(start)}";
            hudSource.Text = "Текущее положение и состояние не подтверждены";
            hudSource.TooltipText = hudModel.Text + "\n" + hudSource.Text;
        }
        else if (row.Access == false) hudModel.Text = "В этом представлении новые донесения машины недоступны.";
        else if (stored != null) hudModel.Text = "По учёту — в резерве. Сведения с поля появятся после получения донесения.";
        else hudModel.Text = $"Карту заполняют донесения для «{view?.Actor}»; положение пока неизвестно.";
        hudModel.TooltipText = hudSource.TooltipText;
    }

    private bool CanHudRoute(VehicleRow? row) => !episode.Finished && view != null && row is
        { Access: true, Sample: { } sample, Drive: true, CurrentFix: true } && !Stale(sample.SampleUs) &&
        perspectives[role]!.Program == ProgramSpec.Reference && ReferenceHints.CanName(row.Vehicle) &&
        ControlsFunction(view, row.Vehicle, FunctionKind.Drive);

    private InboxItem? FreshHudReport() => view?.Assignment is { } assignment
        ? view.Inbox.Where(m => m.Forwarded is { Environmental: false } mark &&
            episode.NowUs - mark.SampleUs < assignment.MaxAgeUs &&
            episode.NowUs - m.ReceivedUs < assignment.MaxAgeUs).MaxBy(m => m.Forwarded!.SampleUs) : null;

    private void WriteHudFeedback(VehicleRow? row)
    {
        void Say(string text, bool strong = false)
        {
            if (strong) hudFeedback.PushFont(AtlasUi.Bold);
            hudFeedback.AddText(text + "\n");
            if (strong) hudFeedback.Pop();
        }
        if (episode.Finished) { Say("Бой завершён. Откройте разбор цели и результата.", true); return; }
        if (view == null) { Say("Для указания выберите участника в «Чьи сведения»."); return; }
        if (view.Brief.Directive is { } directive)
        {
            bool draft = BattleInputBusy;
            hudFeedback.TooltipText = $"Записанное указание от {HudClock(directive.ChangedUs)} · «{view.Actor}»\n{directive.Text}" +
                (draft ? "\nЭто сведения о прежнем указании. Текст в панели ввода ещё не передан." : "");
            bool first = true;
            void Receipt(string text, bool strong = false)
            {
                Say((draft && first ? "Ранее: " : "") + text, strong);
                first = false;
            }
            if (AnswerFor(view.Brief) == null)
            {
                Receipt($"Указание записано · {HudClock(directive.ChangedUs)}", true);
                Receipt($"Ждём решения «{view.Actor}».");
            }
            else if (directiveRequest is { Request: { Function: FunctionKind.Drive } movement } &&
                     row?.Sample != null && movement.Vehicle == row.Vehicle)
                WriteHudMovement(row, movement, Receipt);
            else if (directiveRequest is { Request: var request } && row?.Sample?.LastResult is { } result &&
                     request.Vehicle == row.Vehicle && result.CommandId == request.Id)
            {
                Receipt($"«{row.Vehicle}» {(result.Accepted ? "принял" : "отклонил")} команду.", true);
                Receipt(result.Accepted ? "Режим и место — выше по снимку. Приём не подтверждает исполнение." : result.Reason);
            }
            else { Receipt($"«{view.Actor}» получил указание.", true); Receipt("Решение и ответ — в ленте; полная история — «Журнал ›»."); }
        }
        else if (FreshHudReport() is { Forwarded: { } mark } report)
        {
            Say($"Получена отметка · {report.Sender}", true);
            Say($"Замер {HudAge(mark.SampleUs)} назад. " + (CanHudRoute(row)
                ? "Можно поручить путь к отметке." : "Подробности — в сообщениях."));
            hudFeedback.TooltipText = report.Text ?? $"Отметка · {PositionText(mark.Estimate)} ±{Measure(mark.ErrorM)} м";
        }
        else if (row?.Sample == null && row?.World == null)
            Say(row == null ? "Указания — в нижней панели. Задача — «По задаче ›»." :
                "Отсутствие донесения не подтверждает потерю машины.");
        else if (row != null && !ControlsFunction(view, row.Vehicle, FunctionKind.Drive))
            Say($"Просмотр «{row.Vehicle}». Право «{view.Actor}» управлять её движением не подтверждено.");
        else Say($"«{view.Actor}» решает, как действовать. Вы можете уточнить его задачу.");
    }

    private void WriteHudMovement(VehicleRow row, Command request, Action<string, bool> say)
    {
        var sample = row.Sample!;
        var result = sample.LastResult;
        bool matched = result?.CommandId == request.Id;
        bool old = !row.Access || Stale(sample.SampleUs);
        hudFeedback.TooltipText += $"\n\n«{view!.Actor}» → «{row.Vehicle}» · запрос №{Message.Number(request.Id)} от {HudClock(request.IssuedUs)}" +
            $"\n{DriveText(request.Target, request.Ground, request.Flight)}" +
            $"\nСнимок {HudClock(sample.SampleUs)} · {HudAge(sample.SampleUs)} назад" +
            (result == null ? "\nВ снимке нет результата команды." :
                $"\n{(matched ? "Ответ на этот запрос" : "Ответ на другую команду")} №{Message.Number(result.CommandId)} · {HudClock(result.AtUs)} · {result.Reason}") +
            "\nПриём команды не подтверждает перемещение. Режим и расстояние описывают только указанный снимок.";
        if (!matched)
        {
            say($"Запрос движения · {HudClock(request.IssuedUs)}", true);
            say("В снимке нет ответа на этот запрос.", false);
            return;
        }
        if (!result!.Accepted)
        {
            hudFeedback.PushColor(Red);
            say($"Движение не принято · {HudClock(result.AtUs)}", true);
            hudFeedback.Pop();
            say((result.Reason.Length > 36 ? result.Reason[..33] + "…" : result.Reason) + " · уточните указание.", false);
            return;
        }
        string order = request.Ground switch
        {
            GroundOrder.Stop => "Стоп принят", GroundOrder.Off => "Выключение принято",
            _ => "Маршрут принят"
        };
        say($"{order} · {HudClock(result.AtUs)}", true);
        if (old) { say("Это результат команды; текущий ход неизвестен.", false); return; }
        if (!sample.Drive && sample.Ground != GroundOrder.Off)
        {
            hudFeedback.PushColor(Red);
            say("По снимку ход недоступен; причина не передана.", true);
            hudFeedback.Pop();
        }
        else if (sample.Ground is GroundOrder.Go or GroundOrder.Reverse)
        {
            string mode = sample.Ground == GroundOrder.Reverse ? "назад" : "вперёд";
            say(GroundDistance(row) is { } distance ? $"Режим: {mode} · до точки {distance}" :
                row.CurrentFix ? $"По снимку: режим «{mode}»." : "Положение не обновлено; перемещение неизвестно.", false);
        }
        else say(sample.Ground switch
        {
            GroundOrder.Stop => "По снимку: режим «Стоп».",
            GroundOrder.Off => "По снимку: привод выключен.",
            _ => "Режим полёта и положение — по снимку выше."
        }, false);
    }

    private void RunHudPrimary()
    {
        if (episode.Finished) ShowResults();
        else if (routeChoice is { Point: not null }) OpenRouteDraft();
        else if (routeChoice != null) { CancelRouteChoice(); RefreshControls(); }
        else if (roster.Length > 0 && CanHudRoute(Selected))
        {
            if (FreshHudReport() is { Forwarded: { } mark } && episode.Terrain.Contains(mark.Estimate)) ChooseReportRoute();
            else ArmRouteChoice();
        }
        else if (roster.Length > 0 && HudActorView(Selected, out _) is int target && target >= 0) ChangeRole(target);
        else if (view != null) ShowBriefing();
        else if (roster.Length > 0) ShowNodes();
        else ShowSession();
    }

    // Text shared by the compact HUD and the expanded progress page. Caller has a contest.
    private (string Title, string Detail) HudObjectiveText(GoalBrief goal)
    {
        var contest = goal.Contest!;
        string title = contest.Kind switch
        {
            BattleKind.Position => contest.Attacking ? "Захватите позицию" : "Не дайте захватить позицию",
            BattleKind.Endurance => contest.Attacking ? "Захватить или уничтожить" : "Удержаться до конца боя",
            BattleKind.Elimination => contest.Attacking ? "Уничтожить цели" : "Сохранить машину",
            _ => contest.Attacking ? "Доставить флаг на базу" : "Не дать унести флаг"
        };
        string detail;
        if (episode.Finished)
        {
            var outcome = episode.Results.Single(r => r.Side == goal.Side);
            title = outcome.Achieved ? "Победа" : "Поражение";
            detail = DebriefText.Referee(outcome, goal, TeamSides);
        }
        else if (contest.Kind is BattleKind.Position or BattleKind.Endurance)
        {
            string count = $"{contest.Progress.HeldUs / 100_000 / 10m:0.#} / {contest.CaptureSeconds} с подряд";
            var notice = episode.CaptureHistory(view?.Actor).LastOrDefault();
            string state = notice?.Stage == CaptureStage.Started ? contest.Attacking ? "Захват идёт" : "Соперник захватывает" :
                notice?.Stage == CaptureStage.Reset ? "Захват прерван" : contest.Attacking ? "Захват не начат" : "Захват соперника";
            string requirement = goal.Function switch
            {
                FunctionKind.Drive => "с рабочим приводом", FunctionKind.Camera => "с рабочим датчиком",
                FunctionKind.Payload => "с готовым оснащением и зарядом", FunctionKind.Controller => "с рабочим контроллером",
                _ => "с доступной связью"
            };
            string rule = contest.Attacking
                ? $"В круге нужна машина захвата {requirement}. Защитники прерывают захват."
                : $"Машина защиты {requirement} в круге прерывает захват.";
            detail = $"{state} · {count}\n{rule}";
        }
        else detail = ContestTask(contest) + "\n" + ContestStatus(goal, view?.Actor);
        return (title, detail);
    }

    private bool UpdateHudObjective()
    {
        if (HudGoal is not { Contest: { } contest } goal) return false;
        var (title, detail) = HudObjectiveText(goal);
        if (contest.Kind is BattleKind.Position or BattleKind.Endurance && !episode.Finished)
        {
            hudObjectiveAttack = contest.Attacking;
            hudObjectiveProgress = Math.Clamp((float)(contest.Progress.HeldUs / 1_000_000d / contest.CaptureSeconds), 0, 1);
        }
        objective.Clear();
        objective.PushFont(AtlasUi.Bold);
        objective.PushFontSize(18);
        objective.AddText(title + "\n");
        objective.Pop();
        objective.Pop();
        objective.AddText(detail.Split('\n')[0]);
        objective.TooltipText = $"{TeamPresentation.Name(goal.Side)} · {ContestRole(contest)}\n{ContestTask(contest)}\n{MissionRule(goal)}\n{ContestStatus(goal, view?.Actor)}";
        if (contest.Kind is BattleKind.Position or BattleKind.Endurance)
            objective.TooltipText += "\nЛичная роль и доступный список — в «По задаче». " +
                "Сигнал судьи не называет причину сброса или машины в круге.";
        return true;
    }
}
