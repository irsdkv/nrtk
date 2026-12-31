using Godot;

namespace Nrtk;

public partial class Workshop
{
    // Authority to execute a file belongs to the current editor session, never to a serialized plan.
    private readonly Dictionary<string, (ActorRole Role, ProgramSpec Program, string Path, string FileSha256)> trusted = [];
    private CancellationTokenSource? preflight;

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
            Title = "Командиры красных и синих · Terra medium",
            DialogText = "Оба штаба получают свои сводки и ставят задачи через игровую связь.\n" +
                "Операторы остаются встроенными. Назначения программ в редакторе не изменятся.\n\n" +
                "Codex CLI отправит в модель состав, игровые сводки, сообщения и указания.\n" +
                "Нужны вход через codex login, сеть и доступ к Terra. Расходуются лимиты аккаунта.",
            OkButtonText = "Подключить и открыть на паузе", CancelButtonText = "Отмена"
        };
        AddChild(dialog);
        dialog.Confirmed += () => { dialog.QueueFree(); StartPlan(true); };
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
        AtlasUi.KeepDialogFocus(this, dialog, dialog.GetCancelButton());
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
        Episode next = CreateBattle(terra);
        TerraGame? game = null;
        Dictionary<string, LocalProgram>? prepared = null;
        try
        {
            if (terra && !next.Finished)
            {
                game = await TerraGame.Connect(next, token);
                TerraStarted!.Invoke(next, game);
                return;
            }
            prepared = next.Finished ? [] : await LocalProgram.PrepareAsync(next.Scenario.Actors,
                trusted.ToDictionary(p => p.Key, p => p.Value.Path), next.Cycle.Memory, token);
            token.ThrowIfCancellationRequested();
            trusted.Clear();
            Started!.Invoke(next, prepared);
        }
        catch
        {
            game?.Dispose();
            if (prepared != null) foreach (var program in prepared.Values) program.Dispose();
            next.Dispose();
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
        var label = Text("Проверяем сценарий и программы…", 20, Colors.White, true);
        label.Position = new(384, 314);
        overlay.AddChild(label);
        var cancel = Button("Отменить проверку", call.Cancel, Mint);
        cancel.Position = new(470, 380);
        cancel.Size = new(220, 38);
        overlay.AddChild(cancel);
        try { await operation(call.Token); }
        catch (OperationCanceledException) when (call.IsCancellationRequested)
        {
            if (IsInstanceValid(this) && IsInsideTree()) Alert("Проверка отменена.");
        }
        catch (Exception error)
        {
            if (IsInstanceValid(this) && IsInsideTree()) Alert(LocalFile.Explain(error), true);
        }
        finally
        {
            preflight = null;
            if (IsInstanceValid(this) && IsInsideTree())
            {
                overlay.QueueFree();
                if (Visible) setup.Show();
            }
        }
    }

    public override void _ExitTree() => preflight?.Cancel();
}
