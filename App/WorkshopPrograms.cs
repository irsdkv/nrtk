using Godot;

namespace Nrtk;

public partial class Workshop
{
    // Authority to execute a file belongs to the current editor session, never to a serialized plan.
    private readonly Dictionary<string, (ActorRole Role, ProgramSpec Program, string Path, string FileSha256)> trusted = [];
    private CancellationTokenSource? preflight;
    private Action<string>? preflightStatus;
    private Action? preflightRefresh;
    private string terraInitialInstruction = "";
    private PlayerInstructionDuration terraInitialDuration = PlayerInstructionDuration.UntilCancelled;
    private DecisionMode terraMode = DecisionMode.Interactive;
    private TerraProvider terraProvider = TerraProvider.CodexCli;
    private string? terraModel, terraRegistration;
    internal PlanAccountActions? PlanUiActions { get; init; }

    private void ProgramForm(ActorProfile actor)
    {
        var spec = actor.Program;
        string id = spec.External ? $"Локальная · {spec.Id}" : "Контрольная";
        Note($"{Organization.RoleName(actor.Role)}   /   {id} · версия {spec.Version}");
        string limit = spec.MaxInputBytes is { } bytes ? $"   ·   Вход до {bytes} Б" : "";
        Note((spec.AcceptsText ? "Поддерживает текст" : "Без поддержки текста") +
            (spec.InitialMemory == null ? "   ·   Без памяти" : "   ·   С памятью") + limit);
        var path = Field("");
        path.Name = "Executable";
        RegisterPlanText(path, $"Исполняемый файл · участник «{actor.Actor}»");
        path.MouseEntered += () => path.TooltipText = path.Text;
        path.PlaceholderText = "Полный путь к исполняемому файлу";
        if (trusted.TryGetValue(actor.Actor, out var approved)) path.Text = approved.Path;
        else if (spec.External) Note("Файл не подключён. Выберите файл и подтвердите запуск или назначьте контрольную программу.");
        if (spec.External)
            form.AddChild(Act("Назначить контрольную программу", () =>
                UpdatePlan(WithActor(actor with { Program = ProgramSpec.Reference })), null, true));

        form.AddChild(Text("Исполняемый файл агента", 16, Ink, true));
        var row = Row();
        path.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(path);
        row.AddChild(Act("Выбрать файл", () =>
        {
            var picker = new FileDialog
            {
                Title = "Исполняемый файл агента", Access = FileDialog.AccessEnum.Filesystem,
                FileMode = FileDialog.FileModeEnum.OpenFile
            };
            AddChild(picker);
            var source = scenario;
            FieldVoiceRow.BindFileName(picker, () => ReferenceEquals(source, scenario) && person == actor.Actor,
                $"Имя файла · программа участника «{actor.Actor}»",
                file =>
                {
                    path.Text = file;
                    Chosen();
                    picker.QueueFree();
                },
                () => Alert("Диктовка отменена. Файл не выбран. Повторите выбор.", true));
            picker.Canceled += picker.QueueFree;
            picker.PopupCentered(new(820, 500));
            AtlasUi.KeepDialogFocus(this, picker, picker.GetCancelButton());
        }, null, true));
        path.TextChanged += _ => Chosen();
        void Chosen()
        {
            pendingFields = true;
            Alert("Файл ещё не запущен. Для назначения подтвердите доверие или сбросьте выбор.");
        }
        Note("Проверка запускает файл. Программа получит права пользователя компьютера. Выбирайте только доверенные программы.");
        Note("При успешной проверке назначаются версия и возможности выбранной программы. Сценарий сохраняет их без пути к файлу и разрешения на запуск.");
        var actions = Row();
        var trust = Act("Доверяю файлу · проверить и назначить", () =>
        {
            if (planNumberVoice.Busy) return;
            if (string.IsNullOrWhiteSpace(path.Text)) throw new InvalidDataException("Сначала выберите файл.");
            string file = path.Text;
            CheckPrograms(async token =>
            {
                var (offered, digest) = await LocalProgram.ProbeAsync(file, actor.Role, token);
                token.ThrowIfCancellationRequested();
                if (actor.Side == scenario.PlayerSide && !offered.AcceptsText)
                    throw new InvalidDataException($"Программа «{offered.Id}» не поддерживает текст, необходимый игроку.");
                trusted[actor.Actor] = (actor.Role, offered, file, digest);
                UpdatePlan(WithActor(actor with { Program = offered }), approvedActor: actor.Actor);
            });
        }, Teal, true);
        actions.AddChild(trust);
        void Admission() => trust.Disabled = planNumberVoice.Busy;
        planNumberVoice.ActivityChanged += Admission;
        trust.TreeExiting += () => planNumberVoice.ActivityChanged -= Admission;
        actions.AddChild(Act("Сбросить выбор", () =>
        {
            RefreshPlan();
            Alert("Восстановлено текущее назначение программы.");
        }, null, true));
    }

    public Action<Action> ConfirmStart { get; init; } = null!;

    internal event Action<Episode, TerraGame>? TerraStarted;

    private void ConfirmTerra()
    {
        if (!FieldsReady()) return;
        var dialog = new ConfirmationDialog
        {
            Name = "TerraConsent", Title = "Автономное командование · Terra",
            OkButtonText = "Разрешаю отправку · готовить бой", CancelButtonText = "Отмена"
        };
        var source = scenario;
        bool Current() => GodotObject.IsInstanceValid(dialog) && dialog.Visible && ReferenceEquals(source, scenario);
        var content = new VBoxContainer { CustomMinimumSize = new(600, 0) };
        content.AddThemeConstantOverride("separation", 8);
        void Caption(string value, bool strong = false)
        {
            var label = AtlasUi.Text(value, 15, Ink, strong);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.CustomMinimumSize = new(600, 0); content.AddChild(label);
        }
        Caption("У каждой стороны — командир high. Он сам выбирает от нуля до пяти лейтенантов medium, составляет план и ведёт бой.", true);
        var provider = new OptionButton { Name = "TerraProvider", CustomMinimumSize = new(0, 28) };
        AtlasUi.StyleChoice(provider);
        provider.AddItem("Codex CLI · Terra"); provider.AddItem("Лимит ChatGPT · прямой API");
        provider.Select(terraProvider == TerraProvider.ChatGptPlan ? 1 : 0);
        content.AddChild(provider);
        var disclosure = AtlasUi.Text("", 15, Ink);
        disclosure.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        content.AddChild(disclosure);
        var account = new PlanAccountPanel(Current, PlanUiActions);
        content.AddChild(account);
        bool voiceBusy = false;
        void Admission() => dialog.GetOkButton().Disabled = voiceBusy || provider.Selected == 1 && !account.CanContinue;
        void ProviderChanged()
        {
            disclosure.Text = provider.Selected == 1
                ? "OpenAI получит разрешённые вводные каждой стороны. Они включают карту, состав, сводки, сообщения, указания и историю. Используется лимит выбранного аккаунта ChatGPT или кредиты. Установка Codex CLI не требуется."
                : "Codex CLI отправит в Codex через вашу учётную запись разрешённые вводные каждой стороны. Они включают карту, состав, сводки, сообщения, указания и историю. Нужны codex login, сеть и доступ к Terra. Расходуются лимиты аккаунта.";
            if (provider.Selected == 1) account.Activate(); else account.Deactivate();
            Admission();
        }
        provider.ItemSelected += _ => ProviderChanged();
        account.Changed += Admission;
        Caption("До готовности обеих сторон часы стоят на 00:00. Операторы и бортовые программы исполняют только выбранные поручения. Можно наблюдать весь бой без ввода.");
        if (scenario.Contest is { } rules) Caption("Правило судейства: " + CommandScenarios.Rule(rules.Kind));
        var mode = new OptionButton { Name = "TerraDecisionMode", CustomMinimumSize = new(0, 28) };
        AtlasUi.StyleChoice(mode);
        mode.AddItem("Интерактивный · бой идёт, пока командиры думают");
        mode.AddItem("Сравнение · часы ждут всю вызванную группу");
        mode.Select(scenario.Mode == DecisionMode.Comparison ? 1 : 0);
        content.AddChild(mode);
        Caption(scenario.PlayerSide == null
            ? "Режим исследователя: доступ к обеим сторонам. Предстартовое указание можно дать в режиме игры за сторону."
            : "Игрок · " + TeamPresentation.Name(scenario.PlayerSide) + " → командир своей стороны. Указание необязательно.", true);
        var actions = new HBoxContainer(); content.AddChild(actions);
        var instruction = new TextEdit { Name = "TerraInitialInstruction", WrapMode = TextEdit.LineWrappingMode.Boundary };
        var paper = new StyleBoxFlat { BgColor = AtlasUi.White, BorderColor = AtlasUi.Edge };
        paper.SetBorderWidthAll(1); paper.SetContentMarginAll(8); paper.SetCornerRadiusAll(4);
        instruction.AddThemeStyleboxOverride("normal", paper);
        instruction.AddThemeStyleboxOverride("read_only", paper);
        instruction.AddThemeFontOverride("font", AtlasUi.Body);
        instruction.AddThemeFontSizeOverride("font_size", 16);
        instruction.AddThemeColorOverride("font_color", Ink);
        instruction.AddThemeColorOverride("font_placeholder_color", Muted);
        instruction.AddThemeColorOverride("font_readonly_color", Ink);
        instruction.AddThemeColorOverride("caret_color", Teal);
        instruction.CustomMinimumSize = new(600, 90);
        instruction.PlaceholderText = "Необязательное указание командиру перед подготовкой…";
        instruction.Text = terraInitialInstruction;
        instruction.Editable = scenario.PlayerSide != null;
        content.AddChild(instruction);
        var duration = new OptionButton { Name = "TerraInitialDuration", Disabled = scenario.PlayerSide == null,
            CustomMinimumSize = new(0, 28) };
        AtlasUi.StyleChoice(duration);
        duration.AddItem("Разовое · учесть при подготовке"); duration.AddItem("До отмены · сохранять в следующих решениях");
        duration.Select((int)terraInitialDuration); content.AddChild(duration);
        var voiceReview = new VBoxContainer(); content.AddChild(voiceReview);
        Action? cancelVoice = null;
        if (scenario.PlayerSide != null)
            cancelVoice = VoiceInput.Attach(actions, voiceReview, instruction, Current,
                () => "Предстартовое указание · командир " + TeamNames.Genitive(source.PlayerSide!).ToLowerInvariant(),
                activeChanged: active => { voiceBusy = active; mode.Disabled = duration.Disabled = provider.Disabled = active; Admission(); });
        dialog.Canceled += () => { cancelVoice?.Invoke(); account.Deactivate(); };
        dialog.Confirmed += () =>
        {
            cancelVoice?.Invoke();
            if (!Current()) { Alert("План изменился. Откройте подключение заново; ничего не отправлено.", true); return; }
            if (provider.Selected == 1 && !account.CanContinue) return;
            terraInitialInstruction = instruction.Text;
            terraInitialDuration = (PlayerInstructionDuration)duration.Selected;
            terraMode = mode.Selected == 1 ? DecisionMode.Comparison : DecisionMode.Interactive;
            terraProvider = provider.Selected == 1 ? TerraProvider.ChatGptPlan : TerraProvider.CodexCli;
            terraModel = terraProvider == TerraProvider.ChatGptPlan ? account.Model : null;
            terraRegistration = terraProvider == TerraProvider.ChatGptPlan ? account.Registration : null;
            dialog.GetParent().QueueFree(); StartPlan(true);
        };
        var scroll = new ScrollContainer { CustomMinimumSize = new(650, 480),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(content);
        AtlasUi.ShowDialog(this, dialog, scroll, "КОМАНДИРЫ · ЯВНОЕ СОГЛАСИЕ НА ОТПРАВКУ", closeOnConfirm: false);
        ProviderChanged();
    }

    private void StartPlan() => StartPlan(false);

    private void StartPlan(bool terra)
    {
        if (planNumberVoice.Busy) return;
        if (scenario.Budget is { } budget)
        {
            var quote = PlanQuote(scenario, budget.Side);
            if (!quote.Affordable)
            {
                Alert($"«{TeamPresentation.Name(budget.Side)}» · {PlanTotal(quote)} кр. Измените состав или запас перед боем.", true);
                return;
            }
        }
        ConfirmStart(() => PreparePrograms(terra));
    }

    private void PreparePrograms(bool terra) => CheckPrograms(async token =>
    {
        Episode next;
        try { next = CreateBattle(terra); }
        catch (FileNotFoundException) when (terra && terraProvider == TerraProvider.CodexCli)
        {
            throw new InvalidOperationException("Нужен Codex CLI 0.179.0 или новее. Установите его и выполните codex login, затем повторите подготовку. Бой не начат.");
        }
        TerraGame? game = null;
        Dictionary<string, LocalProgram>? prepared = null;
        try
        {
            if (terra && !next.Finished)
            {
                if (!string.IsNullOrWhiteSpace(terraInitialInstruction) && next.PlayerSide is { } side)
                {
                    var commander = next.Scenario.Actors.Single(a => a.Side == side && a.Role == ActorRole.Commander);
                    next.SendPlayerMessage(commander.Actor, PlayerMessageKind.Instruction, terraInitialInstruction, terraInitialDuration);
                }
                ulong started = Time.GetTicksMsec();
                var states = new Dictionary<string, (TerraProgress State, ulong Confirmed)>();
                string Age(ulong since)
                {
                    ulong seconds = (Time.GetTicksMsec() - since) / 1000;
                    return seconds < 60 ? $"{seconds} с" : $"{seconds / 60} мин {seconds % 60:00} с";
                }
                void RenderProgress()
                {
                    var visible = states.Values.Where(s => next.PlayerSide == null || s.State.Side == next.PlayerSide).ToArray();
                    var opponent = states.Values.Where(s => next.PlayerSide != null && s.State.Side != next.PlayerSide).ToArray();
                    preflightStatus?.Invoke("Подготовка · игровое время 00:00\nСрок размышления не ограничен.\n\n" +
                        (visible.Length == 0 ? $"Ожидаем первого подтверждения командования · прошло {Age(started)}." :
                            string.Join("\n\n", visible.Select(s =>
                                $"{s.State.Actor} · Terra {s.State.Effort} · {(s.State.Ready ? "готов" : s.State.Phase)}\n" +
                                $"Инструментов: {s.State.ToolCalls} · ошибок: {s.State.ToolErrors} · завершено ответов: {s.State.CompletedDecisions}\n" +
                                $"Последнее подтверждение {Age(s.Confirmed)} назад · {s.State.Detail}"))) +
                        (opponent.Length == 0 ? "" : "\n\nДругая сторона · " + (opponent.All(s => s.State.Ready) ? "готова" : "готовится")));
                }
                preflightRefresh = RenderProgress;
                bool showProgress = true;
                var progress = new Progress<TerraProgress>(state =>
                {
                    if (!showProgress || token.IsCancellationRequested) return;
                    states[state.Actor] = (state, Time.GetTicksMsec());
                    RenderProgress();
                });
                RenderProgress();
                try
                {
                    var account = terraProvider == TerraProvider.ChatGptPlan
                        ? PlanAuth.Shared.Bind(terraRegistration ?? throw new InvalidOperationException("Сначала подключите аккаунт ChatGPT.")) : null;
                    game = await TerraGame.Connect(next, token, progress, account);
                }
                finally { showProgress = false; preflightRefresh = null; }
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(next, game.Episode)) { next.Dispose(); next = game.Episode; }
                TerraStarted!.Invoke(next, game);
                return;
            }
            prepared = next.Finished ? [] : await LocalProgram.PrepareAsync(next.Scenario.Actors,
                trusted.ToDictionary(p => p.Key, p => p.Value.Path), next.Cycle.Memory, token);
            token.ThrowIfCancellationRequested();
            trusted.Clear();
            Started!.Invoke(next, prepared);
        }
        catch (Exception error)
        {
            game?.Dispose();
            if (prepared != null) foreach (var program in prepared.Values) program.Dispose();
            next.Dispose();
            if (terra && (next.PlayerSide != null || terraProvider == TerraProvider.ChatGptPlan) && error is not OperationCanceledException)
                throw new InvalidOperationException(terraProvider == TerraProvider.ChatGptPlan
                    ? "Подготовка командования не завершена. " + error.Message + " Проверьте вход, модель и лимиты ChatGPT. Затем повторите. Бой не начат."
                    : "Подготовка командования не завершена. Проверьте codex login, сеть и доступ к Terra; затем повторите. Бой не начат.");
            throw;
        }
    });

    private async void CheckPrograms(Func<CancellationToken, Task> operation)
    {
        using var call = new CancellationTokenSource();
        preflight = call;
        setup.Hide();
        var overlay = new ColorRect { Size = Size, Color = Ink };
        AddChild(overlay);
        var scroll = new ScrollContainer { Position = new(160, 140), Size = new(840, 410),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, Name = "PreparationProgress" };
        overlay.AddChild(scroll);
        var label = Text("Проверяем сценарий и программы…", 18, Colors.White, true);
        label.CustomMinimumSize = new(800, 0); label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.Name = "ProgramPreparationStatus";
        scroll.AddChild(label);
        preflightStatus = text => { if (IsInstanceValid(label)) label.Text = text; };
        var refresh = new Godot.Timer { WaitTime = 1, Autostart = true };
        refresh.Timeout += () => preflightRefresh?.Invoke();
        overlay.AddChild(refresh);
        var cancel = Button("Отменить подготовку", call.Cancel, Mint);
        cancel.Position = new(470, 590);
        cancel.Size = new(220, 38);
        overlay.AddChild(cancel);
        try { await operation(call.Token); }
        catch (OperationCanceledException) when (call.IsCancellationRequested)
        {
            if (IsInstanceValid(this) && IsInsideTree()) Alert("Проверка отменена.");
        }
        catch (Exception error)
        {
            if (IsInstanceValid(this) && IsInsideTree()) Alert(error is ResponsesFailure ? error.Message : LocalFile.Explain(error), true);
        }
        finally
        {
            preflight = null;
            preflightStatus = null;
            preflightRefresh = null;
            if (IsInstanceValid(this) && IsInsideTree())
            {
                overlay.QueueFree();
                if (Visible) setup.Show();
            }
        }
    }

    public override void _ExitTree() => preflight?.Cancel();
}
