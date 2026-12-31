using Godot;

namespace Nrtk;

public partial class Battle
{
    private TextureRect hudPortrait = null!;
    private MapDrawing? hudDrawing;
    private Label hudModel = null!, hudEquipment = null!, hudSource = null!, hudRecipient = null!;
    private Label hudPortraitHint = null!;
    private readonly Label[] hudVitalTitles = new Label[3], hudVitalValues = new Label[3];
    private RichTextLabel hudFeedback = null!;
    private Button hudPrimary = null!;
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
        hudPortraitHint = Caption("HudPortraitHint", 832, 310, 80, 40, 12);
        hudPortraitHint.HorizontalAlignment = HorizontalAlignment.Center;
        hudPortraitHint.Text = "Нет\nснимка";
        hudModel = Caption("HudModel", 924, 338, 220, 36, 12);
        hudModel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        for (int i = 0; i < 3; i++)
        {
            hudVitalTitles[i] = Caption($"HudVitalTitle{i}", 832 + i * 106, 380, 100, 20, 12);
            hudVitalTitles[i].AddThemeColorOverride("font_color", Muted);
            hudVitalValues[i] = Caption($"HudVitalValue{i}", 832 + i * 106, 400, 100, 24, 14, true);
        }
        hudVitalTitles[0].Text = "Движение";
        hudVitalTitles[1].Text = "Энергия";
        hudVitalTitles[2].Text = "Оснащение";
        hudEquipment = Caption("HudEquipment", 832, 428, 312, 20, 12);
        hudSource = Caption("HudSource", 842, 454, 292, 41, 12);
        hudSource.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        hudSource.AddThemeColorOverride("font_color", Muted);
        hudRecipient = Caption("HudRecipient", 832, 586, 312, 21, 12);
        hudRecipient.AddThemeColorOverride("font_color", Muted);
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
        TreeExiting += () => hudPortrait.Texture?.Dispose();
        SetupMapInstructions();
        SetupHudGoal();
    }

    private void LayoutHudSummary()
    {
        if (hudPrimary == null) return;
        foreach (var control in new Control[] { hudPortrait, hudPortraitHint, hudModel, hudEquipment,
                     hudSource, hudFeedback, hudRecipient, hudPrimary }.Concat(hudVitalTitles).Concat(hudVitalValues))
            control.Visible = !deskExpanded;
        hudPortraitHint.Visible = !deskExpanded && hudPortrait.Texture == null;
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
            GroundOrder.Go => "Вперёд", GroundOrder.Reverse => "Назад", GroundOrder.Stop => "Стоп",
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
        hudPortraitHint.Visible = false;
        hudModel.Text = drawing == null ? "Модель ещё не известна" : MapSprite.Caption(drawing);
        hudModel.TooltipText = drawing == null ? "Модель появится после первого полученного снимка." :
            view == null ? "Изображён известный исследователю состав." :
                "Модель по исходному составу миссии. Изображение не подтверждает исправность или последующие перестройки.";
        hudPortrait.TooltipText = hudModel.TooltipText;
        hudVitalValues[0].Text = row == null ? "—" : MovementSummary(row);
        hudVitalValues[0].TooltipText = "Режим привода и место по указанному источнику. Скорость не передаётся; приём команды сам по себе не подтверждает движение.";
        hudVitalValues[1].Text = HudEnergy(row);
        hudVitalValues[1].TooltipText = row?.Known == true ? row.Energy : "Показаний энергии пока нет.";
        hudVitalValues[2].Text = row?.Known != true ? "—" : row.HasPayload == false ? "Нет орудия" :
            row.Payload == true ? $"Заряды: {row.World?.Charges ?? row.Sample!.Charges}" :
            (row.World?.Charges ?? row.Sample!.Charges) == 0 ? "Нет зарядов" : "Недоступно";
        hudEquipment.Text = row == null ? "Нет источников телеметрии" : EquipmentName(row, drawing);
        hudEquipment.TooltipText = hudEquipment.Text;
        hudVitalValues[2].TooltipText = row?.Sample?.Devices.FirstOrDefault(d => d.Function == FunctionKind.Payload)?.Problem
            ?? (row?.HasPayload == false ? "Снимок сообщает об отсутствии орудия." : "Оснащение и запас зарядов по указанному снимку.");
        bool stale = row?.Sample is { } sample && (Stale(sample.SampleUs) || !row.Access);
        bool weapon = row?.HasPayload == true;
        hudVitalTitles[0].Text = stale ? "Режим тогда" : "Движение";
        hudVitalTitles[1].Text = stale ? "Энергия тогда" : "Энергия";
        hudVitalTitles[2].Text = weapon ? stale ? "Орудие тогда" : "Орудие" : stale ? "Оснащение тогда" : "Оснащение";
        foreach (var value in hudVitalValues) value.AddThemeColorOverride("font_color", stale ? Muted : Ink);
        if (stale)
        {
            if (hudVitalValues[0].Text == "В зоне цели") hudVitalValues[0].Text = "Был в зоне";
            hudEquipment.Text = "В снимке · " + hudEquipment.Text;
        }
        hudSource.Text = row == null ? "Сведения о задаче и почта доступны отдельно." : row.World != null
            ? $"Исследователь · состояние на {HudClock(episode.NowUs)}" : row.Sample is { } reading
                ? stale ? $"Снимок устарел · {HudAge(reading.SampleUs)} назад\nТекущее состояние неизвестно."
                    : $"Замер · {HudAge(reading.SampleUs)} назад\nТелеметрия «{row.Vehicle}»"
                : "";
        if (row?.Access == false && row.Sample != null) hudSource.Text =
            $"Новые снимки недоступны.\nПоследний замер · {HudAge(row.Sample.SampleUs)} назад";
        hudSource.TooltipText = row?.Sample is { } exact && row.ReceivedUs is { } at
            ? $"Замер {Seconds(exact.SampleUs)} · получен {Seconds(at)}\n{hudSource.Text}" : hudSource.Text;
        hudSource.AddThemeColorOverride("font_color", stale || row?.Access == false ? Red : Muted);
        hudRecipient.Text = view == null ? "Исследователь · без указаний участникам" : $"Получатель указания · {view.Actor}";
        hudRecipient.TooltipText = view == null ? "Для указаний выберите участника в «Чьи сведения»." :
            $"Вы смотрите {row?.Vehicle ?? "задачу участника"}. Указание получит {view.Actor}. Выбор машины не меняет адресата и права управления.";
        hudPrimary.Text = episode.Finished ? "Разобрать результат  ›" : view == null ?
            row == null ? "Участники и программы…" : "Оснащение и диагностика…" :
            perspectives[role]!.Program.AcceptsText ? $"Дать указание · {view.Actor}" : $"Вводные · {view.Actor}";
        if (CanStartFromCard) hudPrimary.Text = "Начать бой";
        hudPrimary.TooltipText = episode.Finished ? "Цели, известные причины и результат боя" : hudRecipient.TooltipText;
        hudFeedback.Clear();
        hudFeedback.TooltipText = "";
        WriteHudFeedback(row);
        ApplyHudReadingLayout(row);
        RefreshHudGoal(row);
        UpdateRouteChoice();
    }

    private bool HudHasReading => roster.ElementAtOrDefault(selected)?.Known == true;
    private bool CanStartFromCard => !episode.Finished && episode.Paused && episode.NowUs == 0 &&
        !NeedsProgram && !episode.Cycle.TechnicalPause && view != null && roster.ElementAtOrDefault(selected) is
            { Known: false, Access: true };

    private static string HudEnergy(VehicleRow? row)
    {
        if (row?.Known != true) return "—";
        if ((row.World?.HasBattery ?? row.Sample!.HasBattery) == false) return "Нет батареи";
        double energy = (row.World?.EnergyUj ?? row.Sample!.EnergyUj) / 3.6e9;
        return energy >= 1000 ? $"{energy / 1000:0.##} кВт·ч" :
            energy is > 0 and < .1 ? "<0,1 Вт·ч" : $"{energy:0.#} Вт·ч";
    }

    private void ApplyHudReadingLayout(VehicleRow? row)
    {
        bool known = row?.Known == true;
        hudPortrait.Visible = !deskExpanded && known;
        hudPortraitHint.Hide();
        hudModel.Visible = hudEquipment.Visible = !deskExpanded && known;
        foreach (var value in hudVitalTitles.Concat(hudVitalValues)) value.Visible = !deskExpanded && known;
        units.Position = new(known ? 924 : 832, 300);
        units.Size = new(known ? 220 : 312, 34);
        hudSource.Position = new(known ? 842 : 846, known ? 454 : 362);
        hudSource.Size = new(known ? 292 : 284, known ? 41 : 124);
        hudSource.AddThemeFontSizeOverride("font_size", known ? 13 : 15);
        if (known) return;
        if (row == null) return;
        var stored = view?.Stock.Balances.FirstOrDefault(b => b.Item.Kind == StockKind.Equipment &&
            b.Item.Id == row.Vehicle && b.Stored > 0);
        hudSource.Text = !row.Access ? "Для этой машины доступ к новым донесениям не предоставлен. Положение неизвестно." :
            stored != null ? "По складскому учёту машина находится в резерве. Это не донесение с поля; сведения с поля появятся после получения данных." :
            episode.NowUs == 0 ? $"На карте — исходный план.\nПолученные донесения машины «{row.Vehicle}» будут показаны здесь для участника «{view?.Actor}»." :
            $"Ждём донесение от машины «{row.Vehicle}» для участника «{view?.Actor}».\nПока нет полученных данных.";
        hudSource.TooltipText = hudSource.Text;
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
            hudFeedback.TooltipText = directive.Text;
            if (AnswerFor(view.Brief) == null)
                Say($"Указание записано. Ждём решения «{view.Actor}».", true);
            else if (directiveRequest is { Request: { Function: FunctionKind.Drive } movement } &&
                     row?.Sample != null && movement.Vehicle == row.Vehicle)
                WriteHudMovement(row, movement, Say);
            else if (directiveRequest is { Request: var request } && row?.Sample?.LastResult is { } result &&
                     request.Vehicle == row.Vehicle && result.CommandId == request.Id)
            {
                Say($"«{row.Vehicle}» {(result.Accepted ? "принял" : "отклонил")} команду.", true);
                Say(result.Accepted ? "Режим и место — выше по снимку. Приём не подтверждает исполнение." : result.Reason);
            }
            else { Say($"«{view.Actor}» получил указание.", true); Say("Решение и ответ машины — в сведениях и журнале."); }
        }
        else if (FreshHudReport() is { Forwarded: { } mark } report)
        {
            Say($"Получена отметка · {report.Sender}", true);
            Say($"Замер {HudAge(mark.SampleUs)} назад. " + (CanHudRoute(row)
                ? "Можно поручить путь к отметке." : "Подробности — в сообщениях."));
            hudFeedback.TooltipText = report.Text ?? $"Отметка · {PositionText(mark.Estimate)} ±{Measure(mark.ErrorM)} м";
        }
        else if (row?.Sample == null && row?.World == null)
            Say(row == null ? "Задачи и вводные участника доступны через «Почта и указания…»." :
                episode.NowUs == 0 ? "Начните бой для первых донесений. Указание можно подготовить через «Почта и указания…»." :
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
            say(result.Reason.Length > 90 ? result.Reason[..87] + "…" : result.Reason, false);
            say("Уточните указание; полный ответ — в сведениях.", false);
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
            say("По снимку привод недоступен.", true);
            hudFeedback.Pop();
            say("Причина в снимке не указана. Сведения и журнал → Машина.", false);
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
        else if (CanStartFromCard) Play();
        else if (routeChoice is { Point: not null }) OpenRouteDraft();
        else if (routeChoice != null) { CancelRouteChoice(); RefreshControls(); }
        else if (roster.Length > 0 && CanHudRoute(Selected))
        {
            if (FreshHudReport() is { Forwarded: { } mark } && episode.Terrain.Contains(mark.Estimate)) ChooseReportRoute();
            else ArmRouteChoice();
        }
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
        objective.AddText(detail);
        objective.TooltipText = $"{TeamPresentation.Name(goal.Side)} · {ContestRole(contest)}\n{ContestTask(contest)}\n{MissionRule(goal)}\n{ContestStatus(goal, view?.Actor)}";
        if (contest.Kind is BattleKind.Position or BattleKind.Endurance)
            objective.TooltipText += "\nЛичная роль и доступный список — в «По задаче». " +
                "Сигнал судьи не называет причину сброса или машины в круге.";
        return true;
    }
}
