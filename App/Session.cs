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
        if (CommandConnectionFailed) return "Ошибка командования · откройте «Сеанс»";
        if (terraGame?.Busy == true)
            return cycle.Mode == DecisionMode.Comparison ? "Ждём группу Terra · часы стоят" : "Terra принимает решения · мир продолжает работу";
        if (cycle.Waiting)
            return episode.Paused && cycle.Status.All(s => s.Ready)
                ? "Ответы удержаны"
                : episode.Scenario.Actors.Any(a => TerraGame.IsTerra(a.Program))
                    ? $"Ожидание Terra · {cycle.Waited.TotalSeconds:0.0} с · без срока"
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
        bool alert = !episode.Finished && (NeedsProgram || episode.Cycle.TechnicalPause || CommandConnectionFailed);
        var mode = episode.Cycle.Mode == DecisionMode.Comparison ? "Сравнение" : "Интерактивный";
        bool playerResult = episode.Finished && perspectives[role] != null;
        string text = playerResult ? GroupState() : $"{mode}   ·   {GroupState()}";
        if (sessionState.TooltipText == text) return;
        UpdatePlay();
        sessionState.TooltipText = text;
        sessionState.Text = playerResult ? (episode.Results.Single(r => r.Side == (episode.PlayerSide ?? perspectives[role]!.Side)).Achieved
            ? "Цель достигнута" : "Цель не достигнута") :
            alert ? "Нужно действие" : episode.Cycle.Waiting || terraGame?.Busy == true ? "Ждём решения" : "";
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
            (TerraGame.IsTerra(profile.Program) ? terraGame == null : !programs.ContainsKey(profile.Actor));
        bool Pending(ActorProfile profile) => cycle.TechnicalPause &&
            cycle.Status.Any(s => s.Id.Actor == profile.Actor && !s.Ready);
        bool HiddenTerra(ActorProfile profile) => !VisibleToUser(profile) && TerraGame.IsTerra(profile.Program);
        var hidden = episode.Scenario.Actors.Where(HiddenTerra).ToArray();
        bool Reconnectable(ActorProfile profile) => terraGame != null &&
            (HiddenTerra(profile) ? hidden.Any(a => terraGame.CanReconnect(a.Actor)) : terraGame.CanReconnect(profile.Actor));
        // A hidden slot allows reapproval of its original file or retry of a bound program.
        // Command recovery groups the other side, so its lieutenant count stays private.
        var actors = episode.Scenario.Actors.Where(a => !HiddenTerra(a) && (VisibleToUser(a) || Missing(a) || Pending(a)))
            .Concat(hidden.Where(a => Missing(a) || Pending(a) || terraGame?.CanReconnect(a.Actor) == true)
                .OrderByDescending(a => Pending(a) || terraGame?.CanReconnect(a.Actor) == true).Take(1)).ToArray();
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
        bool terraSession = episode.Scenario.Actors.Any(a => TerraGame.IsTerra(a.Program));
        CaptionAt($"Режим · {mode}\n" + (terraSession
            ? "Размышление Terra без ограничения времени.\n" + (cycle.Mode == DecisionMode.Comparison ? "Часы ждут полную группу решений." : "Принятые действия продолжаются в мире.")
            : $"Общий срок ожидания · {DecisionCycle.Limit.TotalSeconds:0} с\nНа пользовательской паузе время ожидания не расходуется."), 26, 231, 376, 120, Muted);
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
                : HiddenTerra(actor) ? "Командование другой стороны · восстановление"
                : $"Программа другой стороны {++anonymous}");
        }
        int focus = Array.FindIndex(actors, a => Missing(a) || Pending(a) || Reconnectable(a));
        if (focus < 0) focus = Array.FindIndex(actors, a => a.Actor == selectedActor);
        choice.Select(Math.Max(0, focus));
        var detail = CaptionAt("", x, 209, width, 94, Ink);
        var retry = SheetButton("Повторить вызов", x, 311, 209);
        retry.Name = "ProgramRetry";
        var disconnect = SheetButton("Прервать размышление", x + 227, 311, 270);
        disconnect.Name = "TerraDisconnect";
        Paint(disconnect, Red, Colors.White);
        CaptionAt("Повтор использует те же вводные и память. Готовые ответы других участников сохраняются.", x, 355, width, 36, Muted, 14);

        var heading = CaptionAt("Исполняемый файл агента", x, 397, width, 34, Teal, 18);
        bool planBacked = terraSession && TerraGame.ProviderFor(episode.Scenario) == TerraProvider.ChatGptPlan;
        string? planRegistration = null, planAccountLabel = null;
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
        connect.Name = "ConnectProgram";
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

        var accountSettings = SheetButton("Аккаунт ChatGPT и лимиты…", x, 443, width);
        accountSettings.Name = "PlanAccountSettings";
        accountSettings.Visible = false;
        accountSettings.Pressed += () =>
        {
            if (!planBacked || pathVoice.Busy) return;
            var source = episode;
            var sourceSheet = sheet;
            var dialog = new ConfirmationDialog { Name = "PlanReconnectAccount", Title = "Лимит ChatGPT", OkButtonText = "Выбрать аккаунт", CancelButtonText = "Отмена" };
            bool Current() => GodotObject.IsInstanceValid(dialog) && dialog.Visible && ReferenceEquals(source, episode) &&
                ReferenceEquals(sourceSheet, sheet) && episode.Cycle == cycle;
            var accountPanel = new PlanAccountPanel(Current, PlanUiActions)
            {
                BeforeSignOut = () =>
                {
                    planRegistration = planAccountLabel = null;
                    if (terraGame != null)
                        foreach (var agent in terraGame.Agents)
                            if (terraGame.CanDisconnect(agent.Actor)) terraGame.Disconnect(agent.Actor);
                    updatePrograms?.Invoke();
                }
            };
            accountPanel.CustomMinimumSize = new(600, 0);
            accountPanel.Changed += () => dialog.GetOkButton().Disabled = !accountPanel.CanContinue;
            dialog.Canceled += accountPanel.Deactivate;
            dialog.Confirmed += () =>
            {
                if (!Current() || !accountPanel.CanContinue) return;
                planRegistration = accountPanel.Registration;
                planAccountLabel = accountPanel.AccountLabel;
                accountPanel.Deactivate();
                dialog.GetParent().QueueFree();
                updatePrograms?.Invoke();
            };
            AtlasUi.ShowDialog(this, dialog, accountPanel, "ВХОД НЕ ОТПРАВЛЯЕТ ДАННЫЕ БОЯ", closeOnConfirm: false);
            accountPanel.Activate(terraGame?.PlanRegistration, TerraGame.ModelFor(episode.Scenario));
        };

        Paint(end, Red, Colors.White);

        CancellationTokenSource? checking = null;
        sheet!.TreeExiting += () =>
        {
            updatePrograms = null;
            checking?.Cancel();
        };
        choice.ItemSelected += _ => { path.Clear(); result.Text = ""; };
        disconnect.Pressed += () =>
        {
            var actor = actors[choice.Selected];
            if (checking != null || !VisibleToUser(actor) || terraGame?.CanDisconnect(actor.Actor) != true) return;
            terraGame.Disconnect(actor.Actor);
            episode.Advance(0);
            result.Text = "Размышление прервано. Уже принятая работа в мире сохраняется. Переподключите командира" +
                (cycle.TechnicalPause ? " и повторите вызов." : ", затем продолжите бой.");
            updatePrograms?.Invoke();
        };
        retry.Pressed += () =>
        {
            var actor = actors[choice.Selected];
            bool retried = false;
            if (checking == null)
                foreach (var target in HiddenTerra(actor) ? hidden : [actor])
                    if (!Missing(target)) retried |= cycle.Retry(target.Actor);
            if (retried)
            {
                result.AddThemeColorOverride("font_color", Teal);
                result.Text = "Повторный вызов отправлен. Бой на паузе.";
            }
        };
        connect.Pressed += async () =>
        {
            if (pathVoice.Busy) return;
            var actor = actors[choice.Selected];
            bool reconnect = TerraGame.IsTerra(actor.Program) && terraGame != null;
            if (checking != null || (reconnect ? !Reconnectable(actor) : !episode.CanBind(actor.Actor))) return;
            using var token = checking = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            result.AddThemeColorOverride("font_color", Teal);
            result.Text = "Проверяем программу и восстановление памяти…";
            updatePrograms!();
            LocalProgram? next = null;
            try
            {
                if (TerraGame.IsTerra(actor.Program))
                {
                    if (planBacked && planRegistration == null)
                        throw new InvalidOperationException("Сначала выберите аккаунт в «Аккаунт ChatGPT и лимиты…». Данные боя не отправлены.");
                    if (planBacked && terraGame != null && terraGame.PlanRegistration != planRegistration)
                        throw new InvalidOperationException("Этот бой закреплён за другим аккаунтом ChatGPT. Выберите его и повторите подключение.");
                    if (reconnect)
                    {
                        foreach (var target in HiddenTerra(actor) ? hidden : [actor])
                            if (terraGame!.CanReconnect(target.Actor)) await terraGame.Reconnect(target.Actor, token.Token);
                        if (token.IsCancellationRequested || episode.Cycle != cycle) return;
                        result.Text = (HiddenTerra(actor) ? "Командование другой стороны восстановлено. " : "Командир переподключён. ") +
                            (cycle.TechnicalPause ? "Повторите вызов с сохранёнными вводными; прежняя попытка не применяется."
                                : "Вернитесь на карту и продолжите бой. Если незавершённый вызов остановит часы, откройте «Сеанс» и повторите его.");
                    }
                    else
                    {
                        var account = planBacked ? PlanAuth.Shared.Bind(planRegistration!) : null;
                        var connected = await TerraGame.Connect(episode, token.Token, planAccount: account);
                        if (token.IsCancellationRequested || episode.Cycle != cycle) { connected.Dispose(); return; }
                        if (!ReferenceEquals(episode, connected.Episode))
                        {
                            connected.Dispose();
                            throw new InvalidOperationException("При восстановлении должен сохраняться исходный бой. Подключение отменено.");
                        }
                        terraGame = connected;
                        result.Text = "Командиры и лейтенанты переподключены с сохранённым состоянием. Вернитесь на карту и продолжите бой.";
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
                result.Text = HiddenTerra(actor) ? planBacked
                    ? "Не удалось восстановить командование другой стороны. Проверьте вход, выбранную модель и лимиты ChatGPT. Затем повторите подключение."
                    : "Не удалось восстановить командование другой стороны. Проверьте codex login, сеть и доступ к Terra; затем повторите подключение." :
                    VisibleToUser(actor) || TerraGame.IsTerra(actor.Program) ? error.Message :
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
            bool pending = HiddenTerra(actor) ? hidden.Any(Pending) : cycle.TechnicalPause && call is { Ready: false };
            bool disabled = checking != null || episode.Finished;
            end.Visible = NeedsProgram || cycle.TechnicalPause;
            end.Disabled = disabled;
            choice.Disabled = checking != null;
            retry.Disabled = disabled || !pending || Missing(actor);
            bool terra = TerraGame.IsTerra(actor.Program);
            var terraAgent = terraGame?.Agents.FirstOrDefault(a => a.Actor == actor.Actor);
            disconnect.Visible = terra && VisibleToUser(actor) &&
                terraAgent?.Deciding == true;
            disconnect.Disabled = disabled || terraGame?.CanDisconnect(actor.Actor) != true;
            heading.Text = terra ? planBacked ? "Лимит ChatGPT · " + TerraGame.ModelFor(episode.Scenario)
                : "Terra · командир high, лейтенанты medium" : "Исполняемый файл агента";
            path.Visible = browse.Visible = !terra;
            accountSettings.Visible = terra && planBacked;
            accountSettings.Disabled = disabled || pathVoice.Busy;
            accountSettings.Text = planAccountLabel == null ? "Аккаунт ChatGPT и лимиты…" : $"{planAccountLabel} · аккаунт и лимиты…";
            accountSettings.ClipText = true;
            accountSettings.TooltipText = accountSettings.Text;
            warning.Text = terra
                ? planBacked
                    ? "Разрешённые вводные, история, сообщения и указания отправляются в OpenAI. Используется лимит выбранного аккаунта ChatGPT или кредиты. Командир high, лейтенанты medium. Сохранение не хранит аккаунт и согласие."
                    : "Разрешённые вводные, история, сообщения и указания командиров и лейтенантов отправляются в Codex раздельно через ваш аккаунт. Нужен codex login; расходуются лимиты. Сохранение не хранит разрешение на подключение."
                : "Программа получит права пользователя компьютера. Для продолжения нужны та же версия, возможности и поддержка сохранённой памяти.";
            connect.Text = terra ? terraGame == null ? "Разрешаю · подключить всех" :
                HiddenTerra(actor) ? "Разрешаю · восстановить сторону" : "Разрешаю · переподключить"
                : "Доверяю файлу · подключить";
            path.Editable = !terra && !disabled && episode.CanBind(actor.Actor);
            browse.Disabled = !path.Editable;
            connect.Disabled = pathVoice.Busy || (terra ? disabled || planBacked && planRegistration == null || (terraGame == null ? !Missing(actor) : !Reconnectable(actor))
                : !path.Editable || string.IsNullOrWhiteSpace(path.Text));
            detail.Text = detail.TooltipText = episode.Finished ? "Бой завершён."
                : terra && Missing(actor) ? "Подтвердите отправку вводных для переподключения всех сохранённых командиров и лейтенантов. Мир, приказы и склад сохраняются."
                : HiddenTerra(actor) ? pending || Reconnectable(actor) ? "Нужно восстановить командование другой стороны. Его состав, вводные и ответы скрыты. Повтор касается только незавершённых вызовов." :
                    "Командование другой стороны подключено. Состав и ответы скрыты."
                : Missing(actor) && !VisibleToUser(actor) ? "Для продолжения нужен исходный файл без изменений. Подтвердите доверие повторно."
                : Missing(actor) ? "Для продолжения выберите доверенный файл."
                : terra && terraAgent?.Error is { } sessionError ? $"Сеанс командира прерван · {sessionError}\nПереподключите этого участника." :
                terra && terraAgent is { Deciding: true } agent
                    ? $"Terra {agent.Effort} принимает решение. Срок не ограничен."
                : call == null ? "Открытого вызова нет."
                : terra && call.Error != null ? $"Сбой командира · {call.Error}\nМожно переподключить только этого участника и повторить вызов."
                : call.Error != null ? $"Сбой программы · {(VisibleToUser(actor) ? call.Error : "ошибка вызова")}"
                : !VisibleToUser(actor) ? (pending ? "Можно повторить вызов без замены программы." : "Программа подключена.")
                : $"Цикл {call.Id.Cycle} · попытка {call.Id.Attempt} · " +
                    (call.Ready ? "ответ получен и удержан" : "ожидается ответ");
        };
        updatePrograms();
    }
}
