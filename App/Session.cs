using Godot;

namespace Nrtk;

public partial class Battle
{
    private Label sessionState = null!;
    private Button results = null!;
    private Action? updatePrograms;

    private string GroupState()
    {
        var cycle = episode.Cycle;
        if (episode.Finished)
        {
            var side = episode.PlayerSide ?? perspectives[role]?.Side;
            if (side == null) return "Бой завершён";
            var result = episode.Results.Single(r => r.Side == side);
            return $"{TeamPresentation.Name(side)}   ·   " + (result.Achieved ? "Цель достигнута" : "Цель не достигнута");
        }
        if (NeedsProgram) return "Подключите программы";
        if (cycle.TechnicalPause) return "Техническая пауза";
        if (cycle.Waiting)
            return episode.Paused && cycle.Status.All(s => s.Ready)
                ? "Ответы удержаны"
                : $"Ожидание группы · {cycle.Waited.TotalSeconds:0.0} / {DecisionCycle.Limit.TotalSeconds:0} с";
        return cycle.Opened ? "Идёт цикл решений" : "Между циклами";
    }

    private void SetupSession()
    {
        results = MakeButton("К итогам", 1022, 83, 118, 42, ShowResults);
        results.Name = "Results";
        Paint(results, Teal, Colors.White);
        sessionState = new Label
        {
            Name = "SessionState", Position = new(742, 718), Size = new(398, 33),
            VerticalAlignment = VerticalAlignment.Center, ClipText = true
        };
        sessionState.AddThemeFontSizeOverride("font_size", 14);
        AddChild(sessionState);
        UpdateSession();
    }

    private void UpdateSession()
    {
        RefreshBattleClock();
        if (updatePrograms != null)
        {
            updatePrograms();
            return;
        }
        if (sessionState == null || sheet != null || diagnostics != null || workshop?.Visible == true) return;
        bool alert = !episode.Finished && (NeedsProgram || episode.Cycle.TechnicalPause);
        var mode = episode.Cycle.Mode == DecisionMode.Comparison ? "Сравнение" : "Интерактивный";
        bool playerResult = episode.Finished && perspectives[role] != null;
        string text = playerResult ? GroupState() : $"{mode}   ·   {GroupState()}";
        if (sessionState.TooltipText == text) return;
        UpdatePlay();
        sessionState.TooltipText = text;
        sessionState.Text = playerResult ? (episode.Results.Single(r => r.Side == (episode.PlayerSide ?? perspectives[role]!.Side)).Achieved
            ? "Цель достигнута" : "Цель не достигнута") :
            alert ? "Нужно действие" : episode.Cycle.Waiting ? "Ждём решения" : "";
        sessionState.AddThemeFontSizeOverride("font_size", playerResult ? 13 : 14);
        sessionState.AddThemeConstantOverride("line_spacing", 0);
        sessionState.AddThemeColorOverride("font_color", playerResult ? Ink : alert ? Red : Muted);
        QueueRedraw();
    }

    private void ConfirmProgramStop(Label result)
    {
        var active = episode;
        var owner = sheet!;
        var dialog = new ConfirmationDialog
        {
            Title = "Завершить бой с технической ошибкой?",
            DialogText = "Этот сеанс нельзя будет продолжить. Ответы цикла и запрос сохранения будут отменены.\n" +
                (MissingSave() == null ? "Сохранение на диске не изменится." : "Нет доступного сохранения."),
            OkButtonText = "Завершить бой", CancelButtonText = "Отмена"
        };
        owner.AddChild(dialog);
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            dialog.QueueFree();
            if (active != episode || owner != sheet) return;
            if (!active.StopForProgramFailure())
            {
                result.AddThemeColorOverride("font_color", Teal);
                result.Text = "Программы готовы. Бой остаётся на паузе.";
                return;
            }
            saveRequested = false;
            RemoveSheet();
            bool stopFailed = DisposePrograms();
            ShowHome();
            active.Dispose();
            string saved = MissingSave() == null ? "Загрузить бой · F9." : "Нет доступного сохранения.";
            home!.Explain($"Сбой программы. {saved}" +
                (stopFailed ? $"\n{LocalProgram.StopWarning}" : ""));
        };
        AtlasUi.PopupDialog(owner, dialog, dialog.GetCancelButton());
    }

    private void ShowSession()
    {
        var cycle = episode.Cycle;
        string? selectedActor = perspectives[role]?.Actor;
        bool VisibleToUser(ActorProfile profile) => episode.PlayerSide == null || episode.PlayerSide == profile.Side;
        bool Missing(ActorProfile profile) => !episode.Finished && profile.Program.External &&
            (profile.Program == TerraGame.Spec ? terraGame == null : !programs.ContainsKey(profile.Actor));
        var statuses = cycle.Status;
        bool Pending(ActorProfile profile) => cycle.TechnicalPause &&
            statuses.Any(s => s.Id.Actor == profile.Actor && !s.Ready);
        // A hidden slot allows reapproval of its original file or retry of a bound program.
        var actors = episode.Scenario.Actors.Where(a => VisibleToUser(a) || Missing(a) || Pending(a)).ToArray();
        ShowSheet("Сеанс   /   Программы и восстановление");
        view = null;
        machines = [];
        roster = [];
        if (page == Page.Event) page = Page.Guide;
        panel.Clear();
        feed.Clear();
        start = stop = printed = 0;

        Put(new ColorRect { Color = new("edf1ec") }, 0, 76, 437, 684);
        CaptionAt("Состояние сеанса", 26, 102, 380, 35, Teal, 20);
        var state = CaptionAt("", 26, 145, 386, 82, Ink, 18);
        string mode = cycle.Mode == DecisionMode.Comparison ? "Сравнение" : "Интерактивный";
        CaptionAt($"Режим · {mode}\nОбщий срок ожидания · {DecisionCycle.Limit.TotalSeconds:0} с\n" +
            "На пользовательской паузе время ожидания не расходуется.", 26, 231, 376, 120, Muted);
        CaptionAt("Сохранение", 26, 397, 380, 34, Teal, 18);
        CaptionAt(archiveView ? "Архив открыт для просмотра. Личное сохранение не изменится."
            : saveRequested ? "Запрошено. Нужны завершение цикла и продолжение боя."
            : episode.CanSave ? "Можно записать бой на карте." : "Запись доступна после завершения цикла.",
            26, 436, 380, 89, Ink);
        CaptionAt("Карта отключена от модели. При возврате интерфейс заново прочитает доступные сведения. Бой останется на паузе.",
            26, 584, 380, 134, Muted);

        const int x = 466, width = 664;
        CaptionAt("Программа агента", x, 102, width, 35, Teal, 20);
        if (actors.Length == 0)
        {
            state.Text = GroupState();
            CaptionAt("В сценарии нет акторов.", x, 168, width, 48, Muted);
            return;
        }
        var choice = Put(new OptionButton
        {
            Name = "ProgramSlot", FitToLongestItem = false, ClipText = true
        }, x, 155, width, 42);
        Paint(choice, Ink, Colors.White);
        int anonymous = 0;
        foreach (var actor in actors)
        {
            choice.AddItem(VisibleToUser(actor)
                ? $"{actor.Actor}   /   {actor.Program.Id} · в. {actor.Program.Version}"
                : $"Программа другой стороны {++anonymous}");
        }
        int focus = Array.FindIndex(actors, a => Missing(a) || Pending(a));
        if (focus < 0) focus = Array.FindIndex(actors, a => a.Actor == selectedActor);
        choice.Select(Math.Max(0, focus));
        var detail = CaptionAt("", x, 209, width, 94, Ink);
        var retry = SheetButton("Повторить вызов", x, 311, 209);
        CaptionAt("С теми же вводными и памятью. Готовые ответы других агентов сохраняются.", x + 227, 297, 437, 69, Muted);

        var heading = CaptionAt("Исполняемый файл агента", x, 397, width, 34, Teal, 18);
        var path = Put(new LineEdit
        {
            Name = "Executable", PlaceholderText = "Полный путь к доверенной программе"
        }, x, 443, 540, 42);
        var field = new StyleBoxFlat { BgColor = Colors.White, BorderColor = Rule };
        field.SetBorderWidthAll(1);
        field.SetCornerRadiusAll(6);
        field.SetContentMarginAll(8);
        path.AddThemeStyleboxOverride("normal", field);
        path.AddThemeStyleboxOverride("read_only", field);
        path.AddThemeColorOverride("font_color", Ink);
        path.AddThemeColorOverride("font_placeholder_color", Muted);
        path.AddThemeColorOverride("font_uneditable_color", Muted);
        StyleTextSelection(path);
        path.AddThemeColorOverride("caret_color", Teal);
        var result = CaptionAt("", x, 643, width, 92, Teal, 17);
        var browse = SheetButton("Выбрать", x + 550, 443, 114, () =>
        {
            var dialog = new FileDialog
            {
                Access = FileDialog.AccessEnum.Filesystem, FileMode = FileDialog.FileModeEnum.OpenFile,
                Title = "Исполняемый файл агента"
            };
            sheet!.AddChild(dialog);
            var selected = actors[choice.Selected].Actor;
            var source = episode;
            FieldVoiceRow.BindFileName(dialog, () => ReferenceEquals(source, episode) && actors[choice.Selected].Actor == selected,
                $"Имя файла · программа участника «{selected}»",
                file => { path.Text = file; dialog.QueueFree(); },
                () =>
                {
                    result.AddThemeColorOverride("font_color", Red);
                    result.Text = "Диктовка отменена. Файл не выбран. Повторите выбор.";
                });
            dialog.Canceled += dialog.QueueFree;
            dialog.PopupCenteredRatio(.75f);
            AtlasUi.KeepDialogFocus(this, dialog, dialog.GetCancelButton());
        });
        var warning = CaptionAt("Программа получит права пользователя компьютера. Для продолжения нужны та же версия, возможности и поддержка сохранённой памяти.",
            x, 493, width, 84, Muted);
        var connect = SheetButton("Доверяю файлу · подключить", x, 588, 313);
        var end = SheetButton("Завершить бой с ошибкой", 26, 532, 332, () => ConfirmProgramStop(result));
        var pathVoiceStatus = Put(new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore }, x, 643, width, 28);
        var pathVoice = Put(new FieldVoiceRow(pathVoiceStatus)
        {
            StatusVisible = visible => { if (GodotObject.IsInstanceValid(result)) result.Visible = !visible; }
        }, x + width - 72, 397, 72, 36);
        pathVoice.Register(path, "Исполняемый файл", () =>
        {
            var source = episode;
            string selected = actors[choice.Selected].Actor;
            return (() => ReferenceEquals(source, episode) && episode.Cycle == cycle && actors[choice.Selected].Actor == selected,
                $"Исполняемый файл · участник «{selected}»");
        });
        path.VisibilityChanged += () => { if (!path.Visible) pathVoice.ClearSelection(); pathVoice.Visible = path.Visible; };
        choice.ItemSelected += _ => pathVoice.ClearSelection();
        pathVoice.ActivityChanged += () => updatePrograms?.Invoke();

        Paint(end, Red, Colors.White);

        CancellationTokenSource? checking = null;
        sheet!.TreeExiting += () =>
        {
            updatePrograms = null;
            checking?.Cancel();
        };
        choice.ItemSelected += _ => { path.Clear(); result.Text = ""; };
        retry.Pressed += () =>
        {
            var actor = actors[choice.Selected];
            if (checking == null && !Missing(actor) && cycle.Retry(actor.Actor))
            {
                result.AddThemeColorOverride("font_color", Teal);
                result.Text = "Повторный вызов отправлен. Бой на паузе.";
            }
        };
        connect.Pressed += async () =>
        {
            if (pathVoice.Busy) return;
            var actor = actors[choice.Selected];
            bool reconnect = actor.Program == TerraGame.Spec && terraGame != null;
            if (checking != null || (reconnect ? !terraGame!.CanReconnect(actor.Actor) : !episode.CanBind(actor.Actor))) return;
            using var token = checking = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            result.AddThemeColorOverride("font_color", Teal);
            result.Text = "Проверяем программу и восстановление памяти…";
            updatePrograms!();
            LocalProgram? next = null;
            try
            {
                if (actor.Program == TerraGame.Spec)
                {
                    if (reconnect)
                    {
                        await terraGame!.Reconnect(actor.Actor, token.Token);
                        if (token.IsCancellationRequested || episode.Cycle != cycle) return;
                        result.Text = "Штаб переподключён. Повторите вызов с сохранёнными вводными.";
                    }
                    else
                    {
                        var connected = await TerraGame.Connect(episode, token.Token);
                        if (token.IsCancellationRequested || episode.Cycle != cycle) { connected.Dispose(); return; }
                        terraGame = connected;
                        result.Text = "Оба штаба подключены. Вернитесь на карту и продолжите бой.";
                    }
                    return;
                }
                next = await LocalProgram.OpenAsync(path.Text, actor, cycle.Memory(actor.Actor), token.Token);
                if (token.IsCancellationRequested || episode.Cycle != cycle) return;
                episode.Bind(actor.Actor, next);
                if (programs.Remove(actor.Actor, out var previous)) previous.Dispose();
                programs[actor.Actor] = next;
                next = null;
                result.Text = cycle.TechnicalPause
                    ? "Программа подключена. Повторите вызов."
                    : "Программа подключена. Бой остаётся на паузе.";
                if (previous?.StopFailed == true)
                {
                    result.AddThemeColorOverride("font_color", Red);
                    result.Text += $"\n{LocalProgram.StopWarning}";
                }
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested || episode.Cycle != cycle) return;
                result.AddThemeColorOverride("font_color", Red);
                result.Text = VisibleToUser(actor) || actor.Program == TerraGame.Spec ? error.Message :
                    "Не удалось подключить программу. Выберите исходный файл без изменений.";
            }
            finally
            {
                next?.Dispose();
                checking = null;
            }
        };

        updatePrograms = () =>
        {
            state.Text = episode.Finished ? GroupState() : $"Пользовательская пауза\n{GroupState()}";
            var actor = actors[choice.Selected];
            var call = cycle.Status.FirstOrDefault(s => s.Id.Actor == actor.Actor);
            bool pending = cycle.TechnicalPause && call is { Ready: false };
            bool disabled = checking != null || episode.Finished;
            end.Visible = NeedsProgram || cycle.TechnicalPause;
            end.Disabled = disabled;
            choice.Disabled = checking != null;
            retry.Disabled = disabled || !pending || Missing(actor);
            bool terra = actor.Program == TerraGame.Spec;
            heading.Text = terra ? "Terra medium · два штаба через Codex CLI" : "Исполняемый файл агента";
            path.Visible = browse.Visible = !terra;
            warning.Text = terra
                ? "Сводки, состав, сообщения и указания обеих сторон отправляются в Codex раздельно. Расходуются лимиты аккаунта. Нужен вход через codex login."
                : "Программа получит права пользователя компьютера. Для продолжения нужны та же версия, возможности и поддержка сохранённой памяти.";
            connect.Text = terra ? terraGame == null ? "Подключить оба штаба" : "Переподключить этот штаб"
                : "Доверяю файлу · подключить";
            path.Editable = !terra && !disabled && episode.CanBind(actor.Actor);
            browse.Disabled = !path.Editable;
            connect.Disabled = pathVoice.Busy || (terra ? disabled || (terraGame == null ? !Missing(actor) : !terraGame.CanReconnect(actor.Actor))
                : !path.Editable || string.IsNullOrWhiteSpace(path.Text));
            detail.Text = detail.TooltipText = episode.Finished ? "Бой завершён."
                : terra && Missing(actor) ? "Подтвердите подключение обоих штабов для продолжения."
                : Missing(actor) && !VisibleToUser(actor) ? "Для продолжения нужен исходный файл без изменений. Подтвердите доверие повторно."
                : Missing(actor) ? "Для продолжения выберите доверенный файл."
                : call == null ? "Открытого вызова нет."
                : terra && call.Error != null ? $"Сбой штаба · {call.Error}\nМожно переподключить только этот штаб и повторить вызов."
                : call.Error != null ? $"Сбой программы · {(VisibleToUser(actor) ? call.Error : "ошибка вызова")}"
                : !VisibleToUser(actor) ? (pending ? "Можно повторить вызов без замены программы." : "Программа подключена.")
                : $"Цикл {call.Id.Cycle} · попытка {call.Id.Attempt} · " +
                    (call.Ready ? "ответ получен и удержан" : "ожидается ответ");
        };
        updatePrograms();
    }
}
