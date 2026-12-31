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
    }

    private void LayoutHudSummary()
    {
        if (hudPrimary == null) return;
        foreach (var control in new Control[] { hudPortrait, hudPortraitHint, hudModel, hudEquipment,
                     hudSource, hudFeedback, hudRecipient, hudPrimary }.Concat(hudVitalTitles).Concat(hudVitalValues))
            control.Visible = !deskExpanded;
        hudPortraitHint.Visible = !deskExpanded && hudPortrait.Texture == null;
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
        return part?.Name ?? device?.Load ?? (row.HasPayload == false ? "Без орудия" : "Оснащение неизвестно");
    }

    private void RefreshHudSummary()
    {
        if (hudPrimary == null) return;
        var row = roster.ElementAtOrDefault(selected);
        var drawing = row == null ? null : HudDrawing(row);
        UpdateHudPortrait(drawing);
        hudPortraitHint.Visible = !deskExpanded && drawing == null;
        hudModel.Text = drawing == null ? "Модель ещё не известна" : MapSprite.Caption(drawing);
        hudModel.TooltipText = drawing == null ? "Модель появится после первого полученного снимка." :
            view == null ? "Изображён известный исследователю состав." :
                "Модель по исходному составу миссии. Изображение не подтверждает исправность или последующие перестройки.";
        hudPortrait.TooltipText = hudModel.TooltipText;
        hudVitalValues[0].Text = row == null ? "—" : MovementSummary(row);
        hudVitalValues[0].TooltipText = "Режим привода и место по указанному источнику. Скорость не передаётся; приём команды сам по себе не подтверждает движение.";
        hudVitalValues[1].Text = row?.Known == true ? row.Energy : "—";
        hudVitalValues[1].TooltipText = row?.Known == true ? row.Energy : "Показаний энергии пока нет.";
        hudVitalValues[2].Text = row?.Known != true ? "—" : row.HasPayload == false ? "Нет орудия" :
            row.Payload == true ? $"Готово · {row.World?.Charges ?? row.Sample!.Charges}" :
            (row.World?.Charges ?? row.Sample!.Charges) == 0 ? "Нет зарядов" : "Недоступно";
        hudEquipment.Text = row == null ? "Нет источников телеметрии" : EquipmentName(row, drawing);
        hudEquipment.TooltipText = hudEquipment.Text;
        bool stale = row?.Sample is { } sample && Stale(sample.SampleUs);
        hudSource.Text = row == null ? "Сведения о задаче и почта доступны отдельно." : row.World != null
            ? $"Исследователь · состояние на {HudClock(episode.NowUs)}" : row.Sample is { } reading && row.ReceivedUs is { } received
                ? $"{(stale ? "Устарело · " : "")}замер {HudAge(reading.SampleUs)} назад · получен {HudAge(received)} назад\nИсточник · телеметрия «{row.Vehicle}»"
                : "Телеметрия ещё не получена.\nМаршрут на карте — исходный план.";
        if (row?.Access == false) hudSource.Text = "Нет доступа к новым снимкам.\n" + (row.Sample != null
            ? $"Последний замер {HudAge(row.Sample.SampleUs)} назад." : "Состояние машины неизвестно.");
        hudSource.TooltipText = row?.Sample is { } exact && row.ReceivedUs is { } at
            ? $"Замер {Seconds(exact.SampleUs)} · получен {Seconds(at)}\n{hudSource.Text}" : hudSource.Text;
        hudSource.AddThemeColorOverride("font_color", stale || row?.Access == false ? Red : Muted);
        hudRecipient.Text = view == null ? "Исследователь · без указаний участникам" : $"Получатель указания · {view.Actor}";
        hudRecipient.TooltipText = view == null ? "Для указаний выберите участника в «Чьи сведения»." :
            $"Вы смотрите {row?.Vehicle ?? "задачу участника"}. Указание получит {view.Actor}. Выбор машины не меняет адресата и права управления.";
        hudPrimary.Text = episode.Finished ? "Разобрать результат  ›" : view == null ?
            row == null ? "Участники и программы…" : "Оснащение и диагностика…" :
            perspectives[role]!.Program.AcceptsText ? $"Дать указание · {view.Actor}" : $"Вводные · {view.Actor}";
        hudPrimary.TooltipText = episode.Finished ? "Цели, известные причины и результат боя" : hudRecipient.TooltipText;
        hudFeedback.Clear();
        hudFeedback.TooltipText = "";
        WriteHudFeedback(row);
        UpdateRouteChoice();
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
            if (AnswerFor(view.Brief) == null)
                Say($"Указание записано. Ждём решения «{view.Actor}».", true);
            else if (directiveRequest is { Request: var request } && row?.Sample?.LastResult is { } result &&
                     request.Vehicle == row.Vehicle && result.CommandId == request.Id)
            {
                Say($"«{row.Vehicle}» {(result.Accepted ? "принял" : "отклонил")} команду.", true);
                Say(result.Accepted ? "Режим и место — выше по снимку. Приём не подтверждает исполнение." : result.Reason);
            }
            else { Say($"«{view.Actor}» получил указание.", true); Say("Решение и ответ машины — в сведениях и журнале."); }
            hudFeedback.TooltipText = directive.Text;
        }
        else if (FreshHudReport() is { Forwarded: { } mark } report)
        {
            Say($"Получена отметка · {report.Sender}", true);
            Say($"Замер {HudAge(mark.SampleUs)} назад. " + (CanHudRoute(row)
                ? "Можно поручить путь к отметке." : "Подробности — в сообщениях."));
            hudFeedback.TooltipText = report.Text ?? $"Отметка · {PositionText(mark.Estimate)} ±{Measure(mark.ErrorM)} м";
        }
        else if (row?.Sample == null && row?.World == null)
            Say(episode.NowUs == 0 ? "Начните бой для первого донесения или задайте участнику указание до старта." : "Ждём донесение. Отсутствие снимка не означает потерю машины.");
        else if (row != null && !ControlsFunction(view, row.Vehicle, FunctionKind.Drive))
            Say($"Просмотр «{row.Vehicle}». Право «{view.Actor}» управлять её движением не подтверждено.");
        else Say($"«{view.Actor}» решает, как действовать. Вы можете уточнить его задачу.");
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
        else if (view != null) ShowBriefing();
        else if (roster.Length > 0) ShowNodes();
        else ShowSession();
    }

    private bool UpdateHudObjective()
    {
        if (HudGoal is not { Contest: { } contest } goal) return false;
        string title = contest.Kind switch
        {
            BattleKind.Position => contest.Attacking ? "Удержать позицию" : "Не дать захватить позицию",
            BattleKind.Endurance => contest.Attacking ? "Захватить или уничтожить" : "Удержаться до конца боя",
            BattleKind.Elimination => contest.Attacking ? "Уничтожить цели" : "Сохранить машину",
            _ => contest.Attacking ? "Доставить флаг на базу" : "Не дать унести флаг"
        };
        string detail;
        if (episode.Finished)
        {
            var outcome = episode.Results.Single(r => r.Side == goal.Side);
            title = outcome.Achieved ? "Цель достигнута" : "Цель не достигнута";
            detail = outcome.Reason;
        }
        else if (contest.Kind is BattleKind.Position or BattleKind.Endurance)
        {
            hudObjectiveAttack = contest.Attacking;
            hudObjectiveProgress = Math.Clamp((float)(contest.Progress.HeldUs / 1_000_000d / contest.CaptureSeconds), 0, 1);
            string count = $"{contest.Progress.HeldUs / 100_000 / 10m:0.#} / {contest.CaptureSeconds} с подряд";
            var notice = episode.CaptureHistory(view?.Actor).LastOrDefault();
            string state = notice?.Stage == CaptureStage.Started ? "Судья · идёт отсчёт" :
                notice?.Stage == CaptureStage.Reset ? "Судья · отсчёт сброшен" : "Судья · отсчёт ещё не идёт";
            detail = $"{(contest.Attacking ? "Удержание" : "Захват атакующих")} · {count}\n{state}";
        }
        else detail = ContestTask(contest) + "\n" + ContestStatus(goal, view?.Actor);
        objective.Clear();
        objective.PushFont(AtlasUi.Bold);
        objective.PushFontSize(18);
        objective.AddText(title + "\n");
        objective.Pop();
        objective.Pop();
        objective.AddText(detail);
        objective.TooltipText = $"{TeamPresentation.Name(goal.Side)} · {ContestRole(contest)}\n{ContestTask(contest)}\n{GoalCondition(goal.Function)}\n{ContestStatus(goal, view?.Actor)}";
        if (contest.Kind is BattleKind.Position or BattleKind.Endurance)
            objective.TooltipText += "\nВ круге нужна подходящая машина атаки и ни одной машины обороны. Иначе отсчёт сбрасывается. " +
                "Для обороны нулевой отсчёт — желаемый результат; её задача не допустить захвата до конца боя.";
        return true;
    }
}
