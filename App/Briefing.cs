using Godot;

namespace Nrtk;

public partial class Battle
{
    private Button instructions = null!;
    private ColorRect? sheet;

    // Both session controls and personal instructions hold the open decision.
    // Only an explicit resume on the map releases the user's pause.
    private Label ShowSheet(string title)
    {
        episode.Paused = true;
        foreach (var control in GetChildren().OfType<Control>()) control.Hide();
        sheet = new ColorRect { Name = "Sheet", Color = new("fbfaf6"), Size = new(1160, 760) };
        AddChild(sheet);
        Put(new ColorRect { Color = Ink }, 0, 0, 1160, 76);
        var titleLabel = CaptionAt(title, 24, 17, 730, 42, Colors.White, 22);
        var clock = CaptionAt($"{(episode.Finished ? "Завершён" : "Пауза")} · {HudClock(episode.NowUs)}",
            766, 17, 210, 42, Mint, 17);
        clock.TooltipText = $"Прошло {Seconds(episode.NowUs)}";
        SheetButton("К карте  ›", 987, 18, 150, CloseSheet);
        return titleLabel;
    }

    private void RemoveSheet()
    {
        RemoveChild(sheet!);
        sheet!.QueueFree();
        sheet = null;
    }

    private void CloseSheet()
    {
        RemoveSheet();
        Refresh();
        ReturnToMap();
    }

    private T Put<T>(T control, int x, int y, int width, int height) where T : Control
    {
        sheet!.AddChild(control);
        control.Position = new(x, y);
        control.Size = new(width, height);
        return control;
    }

    private Label CaptionAt(string text, int x, int y, int width, int height, Color color, int size = 16)
    {
        var label = Put(new Label
        {
            Text = text, ClipText = true, VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        }, x, y, width, height);
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        if (size >= 17) label.AddThemeFontOverride("font", bold);
        return label;
    }

    private Button SheetButton(string text, int x, int y, int width, Action? action = null)
    {
        var button = Put(new Button { Text = text }, x, y, width, 40);
        button.AddThemeFontOverride("font", bold);
        button.AddThemeFontSizeOverride("font_size", 16);
        if (action != null) button.Pressed += action;
        Paint(button, Teal, Colors.White);
        return button;
    }

    private static string Author(TextAuthor author) => author switch
    {
        TextAuthor.Scenario => "сценарий", TextAuthor.Player => "игрок", _ => "исследователь"
    };

    // A written revision can still be newer than the inputs of the open decision.
    // Use the actor’s own answered calls only, independently of the journal page on screen.
    private int checkedThrough;
    private Entry? answered;

    private void ReadAnswers()
    {
        if (view == null) return;
        var events = episode.EventsFor(view.Actor);
        int first = Math.Max(checkedThrough, events.Count - PageSize);
        if (first > checkedThrough) answered = null;
        for (int i = events.Count - 1; i >= first; i--)
        {
            if (events[i] is not { Kind: "decision", Decision.Reply: not null, Input: not null } entry) continue;
            answered = entry;
            break;
        }
        checkedThrough = events.Count;
    }

    private Entry? AnswerFor(ActorBrief brief, bool charter = false)
    {
        if (answered?.Input is not { } input || input.Actor != view?.Actor) return null;
        bool matches = charter ? input.Brief.Charter == brief.Charter :
            brief.DirectiveRevision > 0 && input.Brief.DirectiveRevision == brief.DirectiveRevision &&
            input.Brief.Directive == brief.Directive;
        return matches ? answered : null;
    }

    private string Receipt(ActorBrief brief, bool charter = false)
    {
        if (AnswerFor(brief, charter) is { } decision)
            return $"программа получила · ответ в {At(decision.TimeUs)}";
        if (answered == null && checkedThrough > PageSize)
            return $"нет ответа в последних {PageSize} записях";
        return episode.Finished ? "ответ программы не подтверждён" : "записано · ждём ответа программы";
    }

    private static bool ControlsFunction(ActorView actor, string vehicle, FunctionKind kind) =>
        actor.Brief.Role is ActorRole.Operator or ActorRole.Onboard &&
        actor.Controls.Any(c => c.Actor == actor.Actor && c.Vehicle == vehicle && c.Function == kind) &&
        actor.Permissions.Any(p => p.Allowed && p.Key == new PermissionKey(actor.Actor,
            PermissionKind.Candidate, vehicle, kind));

    private void ShowBriefing()
        => ShowCommunication();

    private void ShowPersonalBriefing(PlayerDirective? initialDirective = null)
    {
        if (view is not { } actor || perspectives[role] is not { } profile) return;
        if (episode.Scenario.Actors.Any(a => TerraGame.IsTerra(a.Program)))
        {
            var commander = episode.Scenario.Actors.FirstOrDefault(a => a.Side == profile.Side && a.Role == ActorRole.Commander);
            if (commander != null) ShowCommunication(draft: initialDirective?.Text, recipient: commander.Actor);
            return;
        }
        var brief = actor.Brief;
        var program = profile.Program;
        bool writable = !episode.Finished && program.AcceptsText;
        var directiveSource = episode;
        int directiveRole = role;
        var sheetTitle = ShowSheet($"Вводные   /   {actor.Actor}   ·   {TeamPresentation.Name(profile.Side)}");
        sheet!.Color = AtlasUi.Paper;
        Put(new ColorRect { Color = AtlasUi.Pale }, 0, 76, 420, 684);
        CaptionAt("Что известно участнику", 24, 97, 372, 34, Teal, 20);
        var info = Put(new RichTextLabel
        {
            Name = "ActorInfo", SelectionEnabled = true, AutowrapMode = TextServer.AutowrapMode.WordSmart
        }, 24, 146, 377, 584);
        info.AddThemeFontOverride("normal_font", AtlasUi.Body);
        info.AddThemeFontSizeOverride("normal_font_size", 16);
        info.AddThemeColorOverride("default_color", Ink);
        StyleTextSelection(info);
        info.AddThemeConstantOverride("line_separation", 4);
        bool controlsPayload = roster.Length > 0 && ControlsFunction(actor, Selected.Vehicle, FunctionKind.Payload);
        WriteInfo(info, actor, program, controlsPayload);

        const int x = 467, width = 646;
        Put(new ColorRect { Color = AtlasUi.White }, 443, 96, 694, 395);
        Put(new ColorRect { Color = AtlasUi.Gold }, 443, 96, 4, 395);
        var heading = CaptionAt("Временное указание", x, 100, width, 36, Ink, 26);
        heading.AddThemeFontOverride("font", AtlasUi.Display);
        var directiveTitle = CaptionAt("", x, 135, width, 26, Teal, 15);
        var directive = Editor("Directive", 164, 80, initialDirective?.Text ?? brief.Directive?.Text ?? "");
        var tasks = brief.Tasks.Where(t => t.State == TaskState.Active).ToArray();
        var binding = Put(new OptionButton
        {
            Name = "TaskBinding", FitToLongestItem = false, ClipText = true,
            TooltipText = "Связанное указание снимается, когда адресат узнаёт о завершении или отмене задачи."
        }, x, 248, width, 36);
        binding.AddItem("Без привязки к задаче");
        foreach (var task in tasks) binding.AddItem($"{task.Id}   /   {task.Text.ReplaceLineEndings(" ")}");
        string? selectedTask = initialDirective == null ? brief.Directive?.TaskId : initialDirective.TaskId;
        binding.Select(1 + Array.FindIndex(tasks, t => t.Id == selectedTask));
        Paint(binding, AtlasUi.Deep, AtlasUi.White);

        var status = CaptionAt("", x, 686, width, 62, Teal, 16);
        status.Name = "EditStatus";
        bool reference = writable && program == ProgramSpec.Reference;
        bool stop = reference && roster.Length > 0 && CanSuggestStop(actor, Selected);
        bool examples = reference && (controlsPayload || stop);
        bool canInsert = examples && ReferenceHints.CanName(Selected.Vehicle);
        if (examples)
        {
            CaptionAt("Вставить в текст", x, 290, 149, 40, Ink);
            if (controlsPayload) Example("Example", "Без воздействия", 618, 184);
            if (stop)
            {
                int left = controlsPayload ? 812 : 618;
                Example("StopExample", "Остановись", left, 138);
                CaptionAt("Только для наземной машины", left + 148, 286, 153, 48, Muted, 15);
            }
        }

        void Example(string name, string phrase, int left, int size)
        {
            string vehicle = Selected.Vehicle;
            var insert = SheetButton(phrase, left, 290, size, () =>
            {
                directive.GrabFocus();
                bool barePrimary = roster.Length == 1 && vehicle == actor.Assignment?.Vehicle &&
                    tasks.Length == 0 && string.IsNullOrWhiteSpace(brief.Charter.Text);
                string? draft = ReferenceHints.Example(directive.Text, phrase, vehicle, barePrimary);
                if (draft == null)
                {
                    status.AddThemeColorOverride("font_color", Red);
                    status.Text = "В тексте уже есть команда. Проверьте её или очистите поле перед вставкой другой фразы.";
                    return;
                }
                directive.Text = draft;
                directive.SetCaretLine(directive.GetLineCount() - 1);
                directive.SetCaretColumn(directive.GetLine(directive.GetCaretLine()).Length);
            });
            insert.Name = name;
            Paint(insert, AtlasUi.Pale, Ink);
            insert.Disabled = !canInsert;
            insert.TooltipText = insert.Disabled ? ReferenceHints.VehicleNameWarning :
                $"Вставить «{phrase}» для «{vehicle}» без передачи программе";
        }

        string hintText = examples && !canInsert ? ReferenceHints.VehicleNameWarning :
            stop ? "«Остановись» запрашивает остановку. «Жди» оставляет принятый маршрут в силе." :
            reference && controlsPayload ? "«Без воздействия» запрещает применение нагрузки. Движение может продолжаться." :
            "Текст меняет вводные этого участника. Решение принимает его программа.";
        var hint = writable ? CaptionAt(hintText, x, 332, width, 46, Muted, 15) : null;
        var editExplanation = CaptionAt(writable ? "Правка попадёт в следующее решение, если останется в силе. Уже принятые команды продолжат действовать."
            : "В журнале на карте видны вводные каждого решения и ответы программы.",
            x, 380, width, 51, Ink, 15);
        var cancel = SheetButton("Отмена", x, 436, 116, CloseSheet);
        cancel.Name = "CancelEdit";
        cancel.TooltipText = "Вернуться к карте без неприменённых правок. Записанные изменения сохранятся.";
        Paint(cancel, AtlasUi.Pale, Ink);
        var clear = SheetButton("Снять указание", 595, 436, 178);
        clear.Name = "ClearDirective";
        Paint(clear, AtlasUi.Pale, Ink);
        var give = SheetButton("Дать указание", 893, 436, 220);
        give.Name = "GiveDirective";

        var charterTitle = CaptionAt("", x, 496, width, 46, Ink, 17);
        directiveTitle.Name = "DirectiveStatus";
        charterTitle.Name = "CharterStatus";
        directiveTitle.MouseFilter = charterTitle.MouseFilter = MouseFilterEnum.Pass;
        string receiptHint = $"Ответ подтверждает получение этой редакции, но не исполнение. При смене роли проверяем последние {PageSize} записей. Вся история доступна в журнале.";
        var charter = Editor("Charter", 544, 80, brief.Charter.Text);
        var apply = SheetButton("Изменить устав", x, 635, 189);
        apply.Name = "ApplyCharter";
        var charterHint = CaptionAt("Постоянная инструкция только этому участнику.", 672, 630, 441, 50, Muted, 15);
        if (reference && hint != null)
        {
            ReferenceHints.Bind(directive, hint, episode.Terrain, live: true, directiveRole: brief.Role);
            ReferenceHints.Bind(charter, charterHint, episode.Terrain, live: true);
        }
        var voiceStatus = Put(new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore }, x, 380, width, 28);
        bool voiceBusy = false;
        var voice = Put(new FieldVoiceRow(voiceStatus)
        {
            ReviewActive = active => { voiceBusy = active; UpdateActions(); },
            StatusVisible = visible => { if (GodotObject.IsInstanceValid(editExplanation)) editExplanation.Visible = !visible; }
        }, 682, 18, 72, 36);
        sheetTitle.Size = new(650, 42);

        string? TaskId() => binding.Selected == 0 ? null : tasks[binding.Selected - 1].Id;
        void Edited() => Update();

        directive.TextChanged += Edited;
        directive.TextSet += Edited;
        charter.TextChanged += Edited;
        charter.TextSet += Edited;
        binding.ItemSelected += _ => Edited();
        apply.Pressed += () => Change(() => episode.SetCharter(actor.Actor, charter.Text), "Устав изменён");
        give.Pressed += () => Change(() => episode.SetDirective(actor.Actor, new(directive.Text, TaskId())), "Указание записано");
        clear.Pressed += () =>
        {
            voice.CancelDictation();
            Change(() =>
            {
                episode.SetDirective(actor.Actor, null);
                binding.Select(0);
                directive.Text = "";
                voice.RefreshSelection();
            }, "Указание снято");
        };
        binding.Disabled = !writable;
        Update();
        Func<(Func<bool> Current, string Target)> Context(string caption, bool taskBound) => () =>
        {
            var source = episode;
            int capturedRole = role, selectedTask = binding.Selected;
            return (() => ReferenceEquals(source, episode) && capturedRole == role && view?.Actor == actor.Actor &&
                (!taskBound || selectedTask == binding.Selected), $"{caption} · участник «{actor.Actor}»" +
                (taskBound ? " · " + (TaskId() ?? "без привязки к задаче") : ""));
        };
        voice.Register(directive, "Временное указание", Context("Временное указание", true),
            reference ? RussianVoice.SuggestCommand : null);
        voice.Register(charter, "Личный устав", Context("Личный устав", false),
            reference ? RussianVoice.SuggestCommand : null);
        binding.ItemSelected += _ => voice.RefreshSelection();
        BindTextSubmit(directive, give, CanApply);

        TextEdit Editor(string name, int y, int height, string text)
        {
            var edit = Put(new TextEdit
            {
                Name = name, Text = text, Editable = writable, WrapMode = TextEdit.LineWrappingMode.Boundary
            }, x, y, width, height);
            var box = new StyleBoxFlat { BgColor = Colors.White, BorderColor = Rule };
            box.SetBorderWidthAll(1);
            box.SetCornerRadiusAll(6);
            box.SetContentMarginAll(10);
            edit.AddThemeStyleboxOverride("normal", box);
            edit.AddThemeStyleboxOverride("read_only", box);
            edit.AddThemeColorOverride("font_color", Ink);
            edit.AddThemeColorOverride("font_readonly_color", Muted);
            StyleTextSelection(edit);
            edit.AddThemeColorOverride("caret_color", Teal);
            edit.AddThemeFontOverride("font", AtlasUi.Body);
            edit.AddThemeFontSizeOverride("font_size", 17);
            return edit;
        }

        bool WriteCurrent() => ReferenceEquals(directiveSource, episode) && role == directiveRole &&
            view?.Actor == actor.Actor && !episode.Finished && program.AcceptsText;
        bool CanApply() => WriteCurrent() && !voiceBusy;
        void UpdateActions()
        {
            apply.Disabled = give.Disabled = !CanApply();
            clear.Disabled = !WriteCurrent() || brief.Directive == null;
        }

        void Update(string? confirmation = null)
        {
            var rule = brief.Charter;
            var saved = brief.Directive;
            bool draft = writable && (directive.Text != (saved?.Text ?? "") || TaskId() != saved?.TaskId);
            bool draftCharter = writable && charter.Text != rule.Text;
            string charterReceipt = $"Личный устав · №{rule.Revision} · {Author(rule.Author)} · {At(rule.ChangedUs)} · {Receipt(brief, true)}";
            string orderReceipt = saved != null
                ? $"№{brief.DirectiveRevision}   ·   {Author(saved.Author)}   ·   {At(saved.ChangedUs)}   ·   {Receipt(brief)}"
                : brief.DirectiveRevision == 0 ? "Действующего указания нет"
                : $"Снято   ·   №{brief.DirectiveRevision}   ·   {Receipt(brief)}";
            charterTitle.Text = draftCharter ? $"Личный устав · черновик не записан · сохранён №{rule.Revision}" : charterReceipt;
            charterTitle.TooltipText = draftCharter ? $"{charterReceipt}\n{rule.Text}" : receiptHint;
            directiveTitle.Text = !draft ? orderReceipt : saved == null ? "Черновик · указание не передано"
                : $"Черновик не передан · сохранено указание №{brief.DirectiveRevision}";
            directiveTitle.TooltipText = !draft ? receiptHint : saved == null ? orderReceipt :
                $"Сохранено указание {orderReceipt}\n{saved.Text}\n" +
                (saved.TaskId == null ? "Без привязки к задаче" : $"Задача · {saved.TaskId}");
            UpdateActions();
            give.Text = saved == null ? "Дать указание" : "Заменить указание";
            cancel.Text = draft || draftCharter ? "Отмена" : "К карте";
            status.AddThemeColorOverride("font_color", Teal);
            string next = draft || draftCharter ? "При выходе несохранённые правки будут потеряны."
                : "Вернитесь к карте и продолжите бой. Проверьте ответ программы в событиях.";
            status.Text = episode.Finished ? "Бой завершён. Доступен только просмотр."
                : !writable ? "Программа не принимает текст."
                : (confirmation ?? "Примените каждую правку отдельно.") + " " + next;
        }

        void Change(Action action, string message)
        {
            if (!CanApply()) return;
            try
            {
                action();
                brief = episode.View(actor.Actor).Brief;
                Update($"{message} в {At(episode.NowUs)}.");
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                status.AddThemeColorOverride("font_color", Red);
                status.Text = error.Message;
            }
        }
    }

    private void WriteInfo(RichTextLabel info, ActorView actor, ProgramSpec program, bool controlsPayload)
    {
        void Heading(string text)
        {
            info.PushFont(bold);
            info.PushColor(Teal);
            info.AddText($"\n{text}\n");
            info.Pop();
            info.Pop();
        }

        var brief = actor.Brief;
        info.AddText($"{Organization.RoleName(brief.Role)} · {(brief.Human ? "человек" : "автоматика")}\n");
        var sample = roster.Length > 0 && Selected.ReceivedUs != null && Selected.Sample is { } reading &&
            !Stale(reading.SampleUs) ? reading : null;
        if (!episode.Finished && ReferenceHints.PayloadAdvice(program, brief.Role, controlsPayload, sample) is { } advice)
            info.AddText((controlsPayload ? $"«{Selected.Vehicle}» · " : "") + advice + "\n");
        else if (!episode.Finished && program == ProgramSpec.Reference &&
            roster.FirstOrDefault(r => ControlsFunction(actor, r.Vehicle, FunctionKind.Payload)) is { } other)
            info.AddText($"Для подсказок по нагрузке выберите на карте машину «{other.Vehicle}».\n");
        if (brief.Division.Length > 0) info.AddText($"Подразделение · {brief.Division}\n");
        if (brief.Superior != null) info.AddText($"Руководитель · {brief.Superior}\n");
        if (brief.InitialInfo.Length > 0) info.AddText(brief.InitialInfo + "\n");
        Heading("Задачи");
        if (brief.Tasks.IsEmpty) info.AddText("Нет известных задач\n");
        foreach (var task in brief.Tasks)
        {
            info.AddText(TaskDescription(task) + "\n");
            if (program == ProgramSpec.Reference && task.State == TaskState.Active)
                info.AddText(ReferenceHints.Summary(task, episode.Terrain) + "\n");
        }
        if (program == ProgramSpec.Reference && !episode.Finished)
        {
            if (roster.Length > 0 && brief.Role is ActorRole.Operator or ActorRole.Onboard)
            {
                Heading($"Указания для машины «{Selected.Vehicle}»");
                MachineExamples(info, actor, Selected, sample);
            }
            if (brief.Role is ActorRole.Commander or ActorRole.Leader)
            {
                var recipients = actor.Addresses.Where(a => a.CanSend && !a.Group &&
                    ReferenceHints.CanName(a.Address) &&
                    actor.Permissions.Any(p => p.Allowed &&
                        p.Key == new PermissionKey(actor.Actor, PermissionKind.AssignTask, a.Address))).ToArray();
                if (recipients.Length > 0)
                {
                    Heading("Как изменить точку поручения");
                    info.AddText("Укажите прежнего адресата. Вместо X Y введите новые координаты в метрах.\n");
                    foreach (var recipient in recipients) info.AddText($"Поручи {recipient.Address}; К точке X Y\n");
                    info.AddText("Полученная вами задача не изменится. «Отмени поручение» не останавливает машину.\n");
                }
            }
            var transfers = Transfers(actor).ToArray();
            if (transfers.Length > 0)
            {
                Heading("Запросить смену управляющего");
                foreach (string command in transfers) info.AddText(command + "\n");
                info.AddText("Проверьте уведомление и номер назначения. При отказе этот запрос не меняет управляющего.\n");
            }
        }
        Heading("Известные назначения");
        if (actor.Controls.IsEmpty) info.AddText("Нет сведений\n");
        foreach (var item in actor.Controls)
            info.AddText($"{item.Vehicle} · {AssignmentText(item.Function, item.Number, item.Actor)}\n");
        Heading("Права");
        if (actor.Permissions.IsEmpty) info.AddText("Нет сведений\n");
        foreach (var permission in actor.Permissions)
        {
            var k = permission.Key;
            var scope = k.Function is { } function ? FunctionProfile.Label(function) : k.Scope;
            info.AddText($"{k.Actor} · {Permission.Label(k.Kind)} · {k.Endpoint}" +
                (scope == null ? "" : $" / {scope}") + (permission.Allowed ? " · да" : " · нет") +
                $" · №{permission.Revision}" + (actor.Administered.Contains(k) ? " · можно изменить" : "") + "\n");
        }
        Heading("Адреса");
        if (actor.Addresses.IsEmpty) info.AddText("Нет известных адресов\n");
        foreach (var address in actor.Addresses)
            info.AddText($"{address.Address}" + (address.Group ? " · группа" : "") + (address.CanSend ? "" : " · нет отправки") + "\n");
        Heading(program == ProgramSpec.Reference ? "Встроенная программа" : $"Программа · {program.Id} / {program.Version}");
        if (program == ProgramSpec.Reference)
        {
            var example = actor.Addresses.Where(a => a.CanSend && ReferenceHints.CanName(a.Address))
                .OrderBy(a => a.Group).FirstOrDefault();
            if (example == null)
                info.AddText("Нет доступного адреса для отправки по команде.\n");
            if (actor.Feeds.IsEmpty)
                info.AddText("Нет источников наблюдений. «Доложи» не пересылает отметки из писем.\n");
            else
            {
                if (!actor.Feeds.Any(f => f.Live))
                    info.AddText("Потоки наблюдений отключены. Для доклада можно использовать прежнюю отметку, пока она свежая.\n");
                else if (example != null)
                    info.AddText($"Пример доклада · Доложи {example.Address}\n");
                info.AddText("Доложи <адрес> — письмо с последней отметкой объекта. Нужны свежие координаты от датчика. " +
                    "Одного направления, сведений о среде или чужого письма недостаточно. Повторы ограничены.\n");
                if (actor.Feeds.Length > 1)
                    info.AddText("«Машина <имя>» ограничивает доклад отметками этой машины.\n");
            }
            info.AddText("Запроси <адрес> — заявка на снабжение.\n\n");
            info.AddText("Если участник ждёт, начните указание со слова «Действуй». " +
                "Разделяйте фразы переносом строки или точкой с запятой.\nЖди\nДействуй\nЖди задачи\n" +
                "Поручи <адресат>\nОтмени поручение\nПодставьте доступные имена и адреса.");
        }
    }

    private static bool CanSuggestStop(ActorView actor, VehicleRow row) =>
        ControlsFunction(actor, row.Vehicle, FunctionKind.Drive) &&
        (row.Sample != null ? row.Sample.Ground != null :
            row.Vehicle != actor.Assignment?.Vehicle || actor.Settings?.Flight == null);

    private void MachineExamples(RichTextLabel info, ActorView actor, VehicleRow row, Telemetry? sample)
    {
        string vehicle = row.Vehicle;
        bool Controls(FunctionKind kind) => ControlsFunction(actor, vehicle, kind);
        if (!FunctionProfile.Kinds.Any(Controls))
        {
            info.AddText("Нет известных назначений с допуском к управлению этой машиной.\n");
            if (perspectives.Length > 1 && vehicle != actor.Assignment?.Vehicle)
                info.AddText($"Esc — к карте. {NextRoleHint()}\n");
            return;
        }
        if (!ReferenceHints.CanName(vehicle))
        {
            info.AddText(ReferenceHints.VehicleNameWarning + "\n");
            return;
        }
        if (actor.Feeds.Length > 1)
            info.AddText("Выбор на карте меняет только просмотр. Укажите машину перед действием.\n");
        if (row.Local && Controls(FunctionKind.Controller))
            info.AddText("Бортовой оператор может выбрать резервный узел при отказе основного.\n");
        void Example(string phrase) => info.AddText($"Машина {vehicle}; {phrase}\n");
        if (Controls(FunctionKind.Drive))
        {
            Example("К точке X Y");
            info.AddText("Подставьте координаты в метрах. «К отметке» требует свежей отметки из входящего письма.\n");
            if (vehicle == actor.Assignment?.Vehicle && actor.Settings?.Flight == null &&
                actor.Objective?.Contest?.Kind is BattleKind.Position or BattleKind.Endurance)
                info.AddText("«К точке» задаёт конечную остановку даже при разведке. " +
                    "Чтобы основная машина продолжила разведку после этой точки, укажите " +
                    "«Разведывай позицию; Через точку X Y» без «К точке» и «Машина …». " +
                    "Устав и активная задача могут задать другой маршрут.\n");
        }
        if (Controls(FunctionKind.Payload))
        {
            Example("Без воздействия");
            Example("Воздействуй");
        }
        if (CanSuggestStop(actor, row))
        {
            Example("Остановись");
            info.AddText("Только на земле, по свежему снимку. На каждую редакцию указания — не больше одного запроса. " +
                "Проверьте ответ машины. После снятия указания движение может возобновиться.\n" +
                "«Жди» не останавливает машину. Чтобы выйти из ожидания, напишите «Действуй» отдельной строкой перед командой.\n");
        }
        if (sample == null)
        {
            info.AddText("Для команды нужен свежий снимок. Проверьте время замера на карте.\n");
            return;
        }
        if (Controls(FunctionKind.Drive) && row.GroundCue is { } cue)
        {
            info.AddText(cue + "\n");
            Example("Задним ходом к точке X Y");
            Example("Выключи привод");
            info.AddText("Остановка и выключение привода отменяют маршрут. При остановке привод остаётся включённым. " +
                "Выключенный привод не расходует энергию. Чтобы снова поехать, укажите точку.\n");
        }
        bool conditional = Controls(FunctionKind.Payload) && sample.Devices.Any(d => d.Use != null);
        if (conditional)
            foreach (var device in sample.Devices)
            {
                if (device.Use is not { } use) continue;
                bool unique = !sample.Devices.Any(d => d.Part == device.Part && d.Use?.Mode == use.Mode && d.Load != device.Load);
                string? name = ReferenceProgram.PayloadName(device.Part, device.Load, use.Mode, unique);
                if (name == null)
                    info.AddText("Имя устройства или нагрузки не подходит для команды.\n");
                else if (use.Mode == DeliveryMode.Drop)
                {
                    Example($"Сбрось {name}");
                    info.AddText("Остановитесь на опоре или зависните. Груз срабатывает при приземлении. Пополнение со склада недоступно.\n");
                }
                else
                {
                    Example($"Примени {name} / 10 20 1");
                    info.AddText($"Замените 10 20 1 на X, Y и высоту Z в метрах. При приёме команды и после подготовки точка должна быть в пределах {use.ReachM} м от устройства. Машина выйдет из строя без возможности ремонта.\n");
                }
                if (use.Mode == DeliveryMode.Drop)
                    info.AddText("Если груз действует по площади, он может задеть и саму машину.\n");
                info.AddText($"Зарядов {device.Charges} · подготовка {At(use.DelayUs)} · расход {use.ShotUj / 1e6:0.######} Дж\n");
                if (device.Problem != null) info.AddText(device.Problem + "\n");
                else if (device.BusyUntilUs > actor.NowUs) info.AddText($"Занято до {At(device.BusyUntilUs)}\n");
            }
        bool work = Controls(FunctionKind.Payload) && sample.Devices.Any(d => d.WorkReachM > 0);
        if (work)
        {
            Example("Работай X Y Z");
            info.AddText("Укажите точку и высоту в метрах. Сначала подведите инструмент на рабочую дистанцию.\n");
        }
        if (Controls(FunctionKind.Camera))
        {
            foreach (var device in sample.Devices.Where(d => d.Function == FunctionKind.Camera))
            {
                info.AddText($"{SensorName(device.Part)} · {SensorState(device)}\n");
                if (ReferenceHints.CanName(device.Part))
                    Example($"{(device.Enabled ? "Выключи" : "Включи")} датчик {device.Part}");
                else info.AddText("Идентификатор датчика не подходит для команды.\n");
            }
        }
        if (Controls(FunctionKind.Mechanics))
            foreach (var part in sample.Mechanisms)
            {
                info.AddText($"{part.Name}\n");
                bool canName = ReferenceHints.CanName(part.Part);
                if (part.Joint is { } joint)
                {
                    if (canName) Example($"Перемести {part.Part} <положение>");
                    info.AddText($"Ход от {joint.Min} до {joint.Max} {(joint.Axis == JointAxis.Yaw ? "рад" : "м")}\n");
                }
                if (!canName)
                {
                    info.AddText("Идентификатор узла не подходит для команды.\n");
                    continue;
                }
                if (part.CanPlace) Example($"Установи {part.Part}");
                if (part.Releasable) Example($"Освободи {part.Part}");
                if (part.Active != null) Example($"Отмени операцию {part.Part}");
            }
        if (work || conditional || Controls(FunctionKind.Camera) || Controls(FunctionKind.Mechanics))
            info.AddText("Для отдельных операций с нагрузкой, датчиком или механизмом программа отправляет " +
                "не более одного запроса на редакцию указания. " +
                "Приём команды не означает завершения. Проверьте следующий снимок.\n");
    }

    private static IEnumerable<string> Transfers(ActorView actor)
    {
        foreach (var current in actor.Controls)
        {
            if (!ReferenceHints.CanNameTransferVehicle(current.Vehicle) ||
                !actor.Permissions.Any(p => p.Allowed && p.Key == new PermissionKey(actor.Actor,
                    PermissionKind.ManageFunction, current.Vehicle, current.Function))) continue;
            string function = current.Function switch
            {
                FunctionKind.Drive => "движение", FunctionKind.Camera => "датчики",
                FunctionKind.Controller => "узлы", FunctionKind.Payload => "нагрузку",
                FunctionKind.Mechanics => "механизмы", _ => throw new ArgumentOutOfRangeException()
            };
            foreach (var (key, allowed, _) in actor.Permissions)
                if (allowed && key.Kind == PermissionKind.Candidate && key.Endpoint == current.Vehicle &&
                    key.Function == current.Function && key.Actor != current.Actor && ReferenceHints.CanName(key.Actor))
                    yield return $"Передай {function} {current.Vehicle} / {key.Actor}";
        }
    }
}
