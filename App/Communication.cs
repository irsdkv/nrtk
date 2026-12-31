using Godot;

namespace Nrtk;

public partial class Battle
{
    private Action? updateMailBoundary;

    // Voice only edits this normal field. Changes of audience, binding or mode cancel its draft.
    partial void AttachCommunicationVoice(Control actions, TextEdit text, Func<bool> current, Func<string> target,
        Func<string, string?> suggest);
    partial void CancelCommunicationVoice();

    private void ShowCommunication(bool mail = false, string? draft = null, string? recipient = null,
        Func<string?>? draftProblem = null, string[]? initialAudience = null, string? initialMailAddress = null)
    {
        if (episode == null) return;
        var active = episode;
        string? perspective = view?.Actor;
        var visible = active.Scenario.Actors.Where(a => active.PlayerSide == null || a.Side == active.PlayerSide).ToArray();
        var eligible = visible.Where(a => a.Program.AcceptsText).ToArray();
        string[]? requestedAudience = initialAudience?.ToArray() ?? (recipient == null ? null : [recipient]);
        if (draft != null && requestedAudience == null && perspective != null) requestedAudience = [perspective];
        bool invalidAudience = requestedAudience != null && (requestedAudience.Length == 0 ||
            requestedAudience.Distinct(StringComparer.Ordinal).Count() != requestedAudience.Length ||
            requestedAudience.Any(id => !eligible.Any(a => a.Actor == id)) ||
            recipient != null && (requestedAudience.Length != 1 || requestedAudience[0] != recipient));
        if (draft != null && requestedAudience == null || invalidAudience)
        {
            AtlasUi.ShowError(this, "Указание недоступно", "Выбранный участник недоступен для указаний игрока. Черновик не передан.");
            return;
        }
        if (initialMailAddress != null && (!mail || perspective == null ||
            !active.View(perspective).Addresses.Any(address => address.CanSend && address.Address == initialMailAddress)))
        {
            AtlasUi.ShowError(this, "Адрес недоступен", "Разрешённый адрес выбранного участника изменился. Почта не открыта; ничего не отправлено.");
            return;
        }
        active.Paused = true;
        RefreshControls();
        var choices = eligible.Select(a => (Label: $"{a.Actor} · {Organization.RoleName(a.Role)}", Actors: new[] { a.Actor }, Custom: false)).ToList();
        foreach (var side in eligible.GroupBy(a => a.Side).Where(g => g.Count() > 1))
        {
            string[] members = side.Select(a => a.Actor).ToArray();
            choices.Add(($"Выбрать участников {TeamPresentation.Genitive(side.Key)}…", members, true));
            choices.Add(($"Все участники {TeamPresentation.Genitive(side.Key)}", members, false));
        }
        if (requestedAudience is { Length: > 1 })
            choices.Insert(0, ("Выбрано: " + string.Join(", ", requestedAudience), requestedAudience, false));
        string? initial = requestedAudience is { Length: 1 } ? requestedAudience[0] : recipient ?? perspective;
        int first = requestedAudience is { Length: > 1 } ? 0 :
            Math.Max(0, choices.FindIndex(c => c.Actors.Length == 1 && c.Actors[0] == initial));
        var dialog = new ConfirmationDialog
        {
            Name = "Communication", Title = "Указание и почта", CancelButtonText = "Отмена"
        };
        var body = new VBoxContainer { CustomMinimumSize = new(700, 0) };
        body.AddThemeConstantOverride("separation", 6);
        var tabs = new HBoxContainer();
        tabs.AddThemeConstantOverride("separation", 8);
        body.AddChild(tabs);
        var instructionTab = AtlasUi.ActionButton("Указание игрока", () => { }, AtlasAction.Secondary);
        instructionTab.Name = "DirectiveMode";
        instructionTab.CustomMinimumSize = new(0, 40);
        var mailTab = AtlasUi.ActionButton("Почта внутри игры", () => { }, AtlasAction.Secondary);
        mailTab.Name = "MailMode";
        mailTab.CustomMinimumSize = new(0, 40);
        tabs.AddChild(instructionTab);
        tabs.AddChild(mailTab);
        var audience = new VBoxContainer();
        audience.AddThemeConstantOverride("separation", 6);
        body.AddChild(audience);
        var audienceSummary = Label("", 15, AtlasUi.Teal, true, 680);
        audienceSummary.Name = "CommunicationAudienceSummary";
        audienceSummary.AutowrapMode = TextServer.AutowrapMode.Off;
        audienceSummary.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        body.AddChild(audienceSummary);
        var contents = new ScrollContainer
        {
            Name = "CommunicationContents", CustomMinimumSize = new(700, 300),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true
        };
        var form = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        form.AddThemeConstantOverride("separation", 6);
        contents.AddChild(form);
        body.AddChild(contents);
        AtlasUi.StyleDetails(contents, "Текст, текущие указания и результат передачи");
        var identity = Label("", 15, AtlasUi.Teal, true, 680);
        identity.Name = "CommunicationTarget";
        identity.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        form.AddChild(identity);
        var fieldActions = new HBoxContainer { Name = "CommunicationFieldActions" };
        form.AddChild(fieldActions);
        var fieldLabel = Label("Текст указания", 15, Ink, true);
        fieldLabel.CustomMinimumSize = new(400, 0);
        fieldLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        fieldActions.AddChild(fieldLabel);
        var text = new TextEdit
        {
            Name = "CommunicationText", CustomMinimumSize = new(548, 94),
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            Text = draft ?? (choices.Count == 0 || requestedAudience is { Length: > 1 } ? "" :
                active.View(choices[first].Actors[0]).Brief.Directive?.Text ?? "")
        };
        var field = new StyleBoxFlat { BgColor = AtlasUi.White, BorderColor = AtlasUi.Edge };
        field.SetBorderWidthAll(1);
        field.SetCornerRadiusAll(4);
        field.SetContentMarginAll(10);
        text.AddThemeStyleboxOverride("normal", field);
        text.AddThemeStyleboxOverride("read_only", field);
        text.AddThemeColorOverride("font_color", Ink);
        text.AddThemeColorOverride("font_placeholder_color", Muted);
        text.AddThemeColorOverride("font_readonly_color", Ink);
        text.AddThemeColorOverride("caret_color", Teal);
        text.AddThemeFontOverride("font", AtlasUi.Body);
        text.AddThemeFontSizeOverride("font_size", 17);
        StyleTextSelection(text);
        form.AddChild(text);
        var feedback = Label("", 14, Muted);
        feedback.Name = "CommunicationFeedback";
        feedback.MaxLinesVisible = 3;
        feedback.MouseFilter = MouseFilterEnum.Pass;
        form.AddChild(feedback);
        var details = new VBoxContainer { Name = "RecipientDetails", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        details.AddThemeConstantOverride("separation", 9);
        form.AddChild(details);
        var meaning = Label("", 14, Muted);
        form.AddChild(meaning);
        var boundary = AtlasUi.ActionButton("К моменту отправки", () => { }, AtlasAction.Secondary);
        boundary.Name = "MailBoundary";
        boundary.CustomMinimumSize = new(0, 38);
        body.AddChild(boundary);
        var status = Label("Черновик · ещё не передан.", 15, Teal, true, 520);
        status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        status.Name = "CommunicationStatus";
        form.AddChild(status);
        form.MoveChild(status, 1);
        var personal = AtlasUi.ActionButton("Устав и задачи…", () => { }, AtlasAction.Link);
        personal.Name = "PersonalBriefing";
        personal.CustomMinimumSize = new(0, 40);
        AtlasUi.Paint(personal, AtlasAction.Link, 12);
        personal.TooltipText = "Открыть личные вводные с этим текстом и привязкой. Черновик не будет передан.";
        tabs.AddChild(personal);

        bool submitted = false;
        (string Sender, string Address, string Text)? boundaryDraft = null;
        string instructionDraft = text.Text, mailDraft = "";
        var recipients = new OptionButton { Name = "DirectiveRecipients", FitToLongestItem = false, ClipText = true };
        foreach (var choice in choices) recipients.AddItem(choice.Label);
        if (choices.Count > 0) recipients.Select(first);
        var sender = new OptionButton { Name = "MailSender", FitToLongestItem = false, ClipText = true };
        foreach (var actor in visible) sender.AddItem($"{actor.Actor} · {Organization.RoleName(actor.Role)}");
        if (visible.Length > 0) sender.Select(Math.Max(0, Array.FindIndex(visible, a => a.Actor == perspective)));
        var address = new OptionButton { Name = "MailAddress", FitToLongestItem = false, ClipText = true };
        var confirm = new CheckBox { Name = "MailConfirmation", Text = "Запросить подтверждение по связи", CustomMinimumSize = new(0, 36) };
        AtlasUi.Paint(confirm, AtlasAction.Choice, 8);
        var snapshots = new Dictionary<string, ActorView>();
        var bindings = new Dictionary<string, OptionButton>();
        var effects = new Dictionary<string, Label>();
        var recipientChecks = new Dictionary<string, CheckBox>();
        var selectedAudience = new HashSet<string>();
        var taskBindings = new Dictionary<string, string>();
        var chosenAddresses = new Dictionary<string, string>();
        if (perspective != null && initialMailAddress != null) chosenAddresses[perspective] = initialMailAddress;
        MailAddress[] addresses = [];
        ActorView? senderSnapshot = null;
        string[]? fixedAudience = draft == null ? null : requestedAudience;
        bool routeRetargeted = false;

        instructionTab.Pressed += () => Mode(false);
        mailTab.Pressed += () => Mode(true);
        personal.Pressed += Personal;
        boundary.Pressed += ReachMailBoundary;
        recipients.ItemSelected += _ =>
        {
            CancelCommunicationVoice();
            DirectiveDetails();
            AudienceChanged();
        };
        sender.ItemSelected += _ => { CancelCommunicationVoice(); MailAddresses(); status.Text = "Отправитель изменён. Текст письма сохранён; проверьте адрес."; Validity(); };
        address.ItemSelected += _ =>
        {
            CancelCommunicationVoice();
            if (Sender() is { } id && addresses.Length > 0) chosenAddresses[id] = addresses[address.Selected].Address;
            MailIdentity();
            status.Text = "Адрес письма изменён. Текст сохранён; проверьте получателя.";
            Validity();
        };
        text.TextChanged += Validity;
        text.TextSet += Validity;
        dialog.Confirmed += Submit;
        dialog.Canceled += () => { CancelMailBoundary(); CancelCommunicationVoice(); if (active == episode) Refresh(); };
        dialog.TreeExiting += () => { CancelMailBoundary(); CancelCommunicationVoice(); };
        dialog.TreeExiting += () =>
        {
            foreach (var choice in new Control[] { recipients, sender, address, confirm })
                if (GodotObject.IsInstanceValid(choice) && choice.GetParent() == null) choice.QueueFree();
        };
        Mode(mail, initial: true);
        AtlasUi.ShowDialog(this, dialog, body, closeOnConfirm: false);
        AttachCommunicationVoice(fieldActions, text, () => Current() && !submitted && boundaryDraft == null &&
            (mail || !routeRetargeted) && text.Editable && (mail ? SelectedAddress() != null : Targets().Length > 0), TargetCaption,
            value => !mail && Targets().Length > 0 && Targets().All(id =>
                eligible.First(actor => actor.Actor == id).Program == ProgramSpec.Reference)
                ? RussianVoice.SuggestCommand(value) : null);
        dialog.SizeChanged += () => dialog.Position = ((Vector2I)GetViewportRect().Size - dialog.Size) / 2;
        text.GrabFocus();
        Validity();

        Label Label(string value, int size, Color color, bool boldText = false, int width = 548)
        {
            var label = AtlasUi.Text(value, size, color, boldText);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.CustomMinimumSize = new(width, 0);
            return label;
        }
        bool Current() => GodotObject.IsInstanceValid(dialog) && dialog.IsInsideTree() && active == episode && view?.Actor == perspective;
        bool CustomAudience() => choices.Count > 0 && choices[recipients.Selected].Custom;
        string[] Candidates() => choices.Count == 0 ? [] : choices[recipients.Selected].Actors;
        string[] Targets() => CustomAudience() ? Candidates().Where(selectedAudience.Contains).ToArray() : Candidates();
        string? Sender() => visible.Length == 0 ? null : visible[sender.Selected].Actor;
        MailAddress? SelectedAddress() => (uint)address.Selected < (uint)addresses.Length ? addresses[address.Selected] : null;
        string TargetCaption()
        {
            if (mail)
                return Sender() is not { } id ? "Текст письма · отправитель не выбран"
                    : SelectedAddress() is not { } target ? $"Текст письма · от «{id}» · выберите разрешённый адрес"
                    : $"Текст письма · от «{id}» → «{target.Address}»" +
                        (target.Group ? " · группа; состав фиксируется при отправке" : "");
            var targets = Targets();
            return targets.Length == 0 ? "Текст указания · никто не выбран"
                : targets.Length == 1 && !CustomAudience() ? $"Текст указания · участник «{targets[0]}»"
                : $"Текст указания · выбрано {targets.Length}: " + string.Join(", ", targets.Select(id => $"«{id}»"));
        }
        void AudienceChanged()
        {
            routeRetargeted = fixedAudience != null && (Targets().Length != fixedAudience.Length ||
                Targets().Any(id => !fixedAudience.Contains(id)));
            ShowIdentity();
            personal.Visible = !mail && Targets().Length == 1;
            status.Text = routeRetargeted ? "Черновик подготовлен для другого участника. Верните его адресата или откройте новое указание."
                : Targets().Length == 0 ? "Отметьте адресатов. Текст сохранён; ничего не передано."
                : "Адресаты изменены. Текст сохранён; проверьте указания и привязки.";
            Validity();
        }
        void ShowIdentity()
        {
            var targets = Targets();
            identity.Visible = mail || targets.Length != 1 || CustomAudience();
            audienceSummary.Visible = identity.Visible;
            audienceSummary.Text = mail ? Sender() is { } from && SelectedAddress() is { } to
                    ? $"От «{from}» → «{to.Address}»" : "Выберите отправителя и разрешённый адрес."
                : targets.Length == 0 ? "Никто не выбран. Отметьте получателей ниже."
                : $"Выбрано {targets.Length}: " + string.Join(", ", targets.Select(id => $"«{id}»"));
            audienceSummary.TooltipText = TargetCaption();
            identity.Text = mail ? Sender() is not { } id ? "Отправитель не выбран."
                    : SelectedAddress() is not { } target ? $"От «{id}» · выберите разрешённый адрес."
                    : $"От «{id}» → «{target.Address}»" + (target.Group ? " · группа; состав фиксируется при отправке" : "")
                : targets.Length == 0 ? "Никто не выбран. Отметьте получателей ниже."
                : $"Выбрано {targets.Length}: " + string.Join(", ", targets.Select(id => $"«{id}»"));
            identity.TooltipText = TargetCaption();
        }
        void Empty(Control parent)
        {
            foreach (var child in parent.GetChildren()) { parent.RemoveChild(child); child.QueueFree(); }
        }
        void AddChoice(string label, OptionButton choice, Control? parent = null, int width = 700)
        {
            parent ??= audience;
            parent.AddChild(Label(label, 14, Ink, true, width));
            choice.CustomMinimumSize = new(width, 36);
            Paint(choice, AtlasUi.White, Ink);
            parent.AddChild(choice);
        }
        void Mode(bool next, bool initial = false)
        {
            if (submitted) return;
            CancelMailBoundary();
            CancelCommunicationVoice();
            if (!initial) { if (mail) mailDraft = text.Text; else instructionDraft = text.Text; }
            if (!mail && next)
            {
                foreach (var (id, binding) in bindings)
                    taskBindings[id] = binding.GetItemMetadata(binding.Selected).AsString();
                bindings.Clear();
                effects.Clear();
                recipientChecks.Clear();
            }
            mail = next;
            contents.ScrollVertical = 0;
            foreach (var choice in new Control[] { recipients, sender, address, confirm })
                if (choice.GetParent() != null) choice.GetParent().RemoveChild(choice);
            Empty(audience);
            AtlasUi.Paint(instructionTab, mail ? AtlasAction.Secondary : AtlasAction.Selected, 12);
            AtlasUi.Paint(mailTab, mail ? AtlasAction.Selected : AtlasAction.Secondary, 12);
            text.Text = mail ? mailDraft : instructionDraft;
            fieldLabel.Text = mail ? "Текст письма" : "Текст указания · пример «Жди задачи»";
            text.PlaceholderText = mail ? "Напишите сообщение выбранному адресу…" : "Напишите временное указание участникам…";
            if (mail)
            {
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 12);
                var from = new VBoxContainer();
                var to = new VBoxContainer();
                row.AddChild(from);
                row.AddChild(to);
                audience.AddChild(row);
                AddChoice("Отправитель внутри игры", sender, from, 344);
                AddChoice("Кому письмо", address, to, 344);
                MailAddresses();
                meaning.Text = "Письмо идёт по игровой связи. Отправка не означает доставку или исполнение; отсутствие ответа не означает отказ. Указание игрока не меняется.";
            }
            else
            {
                AddChoice("Кому", recipients);
                DirectiveDetails();
                meaning.Text = "Указание попадёт в следующее решение, если останется в силе. Устав и принятые команды сохранятся. Исполнение проверяется отдельно.";
            }
            dialog.OkButtonText = mail ? "Отправить письмо" : "Применить указание";
            status.Text = "Черновик · ещё не передан.";
            if (mail && !active.CanSave) status.Text = "Бой продолжится и сам встанет на паузу. Проверьте текст и нажмите «Отправить письмо». Письмо ещё не отправлено.";
            if (!mail && routeRetargeted) status.Text = "Этот черновик подготовлен для другого участника. Верните его адресата или откройте новое указание.";
            personal.Visible = !mail && Targets().Length == 1;
            Validity();
        }
        void DirectiveDetails()
        {
            foreach (var (id, binding) in bindings)
                taskBindings[id] = binding.GetItemMetadata(binding.Selected).AsString();
            Empty(details);
            snapshots.Clear();
            bindings.Clear();
            effects.Clear();
            recipientChecks.Clear();
            ShowIdentity();
            foreach (string id in Candidates())
            {
                var actor = active.View(id);
                snapshots[id] = actor;
                var current = actor.Brief.Directive;
                string selectedBinding = taskBindings.GetValueOrDefault(id, current?.TaskId ?? "");
                var card = new VBoxContainer();
                details.AddChild(card);
                CheckBox? pick = null;
                if (CustomAudience())
                {
                    pick = new CheckBox
                    {
                        Name = "Recipient_" + id, Text = $"{id} · {Organization.RoleName(actor.Brief.Role)}",
                        ButtonPressed = selectedAudience.Contains(id), CustomMinimumSize = new(520, 36), ClipText = true
                    };
                    AtlasUi.Paint(pick, AtlasAction.Choice, 8);
                    pick.TooltipText = pick.Text;
                    card.AddChild(pick);
                    recipientChecks[id] = pick;
                }
                else card.AddChild(Label($"{id} · {Organization.RoleName(actor.Brief.Role)}", 15, Teal, true, 520));
                var effect = Label(InstructionEffect(actor, pick?.ButtonPressed ?? true), 14, Ink, width: 520);
                effect.Name = "InstructionEffect_" + id;
                card.AddChild(effect);
                effects[id] = effect;
                if (actor.Brief.Role is ActorRole.Operator or ActorRole.Onboard)
                {
                    var assigned = actor.Controls.Where(c => c.Actor == id).ToArray();
                    var unconfirmed = assigned.Where(c => !actor.Permissions.Any(p => p.Allowed &&
                        p.Key == new PermissionKey(id, PermissionKind.Candidate, c.Vehicle, c.Function))).ToArray();
                    string? limit = assigned.Length == 0 ? "Управление машиной по доступным сведениям не подтверждено."
                        : unconfirmed.Length > 0 ? "Допуск не подтверждён: " + string.Join(", ", unconfirmed.Select(c =>
                            $"{FunctionProfile.Label(c.Function)} «{c.Vehicle}»")) + "." : null;
                    if (limit != null) card.AddChild(Label(limit, 14, AtlasUi.Rust, width: 520));
                }
                var binding = new OptionButton { Name = "Binding_" + id, FitToLongestItem = false, ClipText = true, CustomMinimumSize = new(520, 34) };
                binding.AddItem("Без привязки к задаче");
                binding.SetItemMetadata(0, "");
                foreach (var task in actor.Brief.Tasks.Where(t => t.State == TaskState.Active))
                {
                    int index = binding.ItemCount;
                    binding.AddItem($"К задаче «{task.Id}»: {task.Text.ReplaceLineEndings(" ")}");
                    binding.SetItemMetadata(index, task.Id);
                    if (task.Id == selectedBinding) binding.Select(index);
                }
                if (selectedBinding.Length > 0 && !actor.Brief.Tasks.Any(t => t.Id == selectedBinding && t.State == TaskState.Active))
                {
                    binding.AddItem($"Задача «{selectedBinding}» больше не действует — выберите привязку");
                    binding.SetItemMetadata(binding.ItemCount - 1, selectedBinding);
                    binding.SetItemDisabled(binding.ItemCount - 1, true);
                    binding.Select(binding.ItemCount - 1);
                }
                binding.ItemSelected += _ => { CancelCommunicationVoice(); status.Text = "Привязка изменена. Проверьте, когда указание должно быть снято."; Validity(); };
                Paint(binding, AtlasUi.Pale, Ink);
                binding.TooltipText = "Указание к задаче снимается, когда участник узнаёт о её завершении или отмене.";
                card.AddChild(binding);
                bindings[id] = binding;
                if (pick != null)
                {
                    binding.Disabled = !pick.ButtonPressed;
                    pick.Toggled += chosen =>
                    {
                        if (submitted) return;
                        CancelCommunicationVoice();
                        if (chosen) selectedAudience.Add(id);
                        else selectedAudience.Remove(id);
                        binding.Disabled = !chosen;
                        effect.Text = InstructionEffect(actor, chosen);
                        AudienceChanged();
                    };
                }
            }
            personal.Visible = Targets().Length == 1;
        }
        string InstructionEffect(ActorView actor, bool selected)
        {
            var current = actor.Brief.Directive;
            if (current == null) return selected ? "Будет задано временное указание." : "Не выбран · временного указания нет.";
            string value = $"№{actor.Brief.DirectiveRevision}: «{current.Text}»" +
                (current.TaskId == null ? " · без привязки" : $" · задача «{current.TaskId}»");
            return selected ? "Заменит указание " + value : "Не выбран · сохранится указание " + value;
        }
        void MailAddresses()
        {
            if (confirm.GetParent() != null) confirm.GetParent().RemoveChild(confirm);
            Empty(details);
            address.Clear();
            senderSnapshot = Sender() is { } id ? active.View(id) : null;
            addresses = senderSnapshot?.Addresses.Where(a => a.CanSend).ToArray() ?? [];
            foreach (var target in addresses) address.AddItem(target.Address + (target.Group ? " · группа" : ""));
            if (addresses.Length > 0)
            {
                string? previous = Sender() is { } actor ? chosenAddresses.GetValueOrDefault(actor) : null;
                address.Select(previous == null ? 0 : Array.FindIndex(addresses, a => a.Address == previous));
            }
            details.AddChild(confirm);
            details.AddChild(Label("Подтверждение тоже передаётся по игровой связи. Оно подтверждает получение письма, а не исполнение текста.", 14, Muted, width: 520));
            MailIdentity();
        }
        void MailIdentity()
        {
            ShowIdentity();
        }
        void CancelMailBoundary()
        {
            if (updateMailBoundary != CheckMailBoundary) return;
            updateMailBoundary = null;
            boundaryDraft = null;
            if (active == episode) active.Paused = true;
        }
        void ReachMailBoundary()
        {
            CancelCommunicationVoice();
            if (boundaryDraft != null)
            {
                CancelMailBoundary();
                status.Text = "Бой остановлен. Текст и адрес письма остались в поле; ничего не отправлено.";
                RefreshControls();
                Validity();
                return;
            }
            if (!Current() || submitted || !mail || active.Finished || active.TechnicallyStopped ||
                Sender() is not { } id || SelectedAddress() is not { } target)
                return;
            if (NeedsProgram || active.Cycle.TechnicalPause && active.Cycle.Status.Any(s => !s.Ready))
            {
                status.Text = "Сначала восстановите программы в «Сеансе». Бой на паузе; текст остался в поле, письмо не отправлено.";
                return;
            }
            if (active.CanSave) { Validity(); return; }
            chosenAddresses[id] = target.Address;
            boundaryDraft = (id, target.Address, text.Text);
            updateMailBoundary = CheckMailBoundary;
            active.Paused = false;
            RefreshControls();
            CheckMailBoundary();
            Validity();
            ShowStatus();
        }
        void CheckMailBoundary()
        {
            if (boundaryDraft is not { } retained) return;
            if (!Current())
            {
                CancelMailBoundary();
                if (GodotObject.IsInstanceValid(dialog) && dialog.IsInsideTree())
                    status.Text = "Сеанс или представление изменились. Письмо не отправлено; текст остался в поле.";
                return;
            }
            string? interruption = active.Finished ? "Бой завершился до отправки."
                : active.TechnicallyStopped ? "Бой прерван."
                : NeedsProgram ? "Нужно подключить программу участника."
                : active.Cycle.TechnicalPause && active.Cycle.Status.Any(s => !s.Ready) ? "Техническая пауза: проверьте программы в «Сеансе»."
                : active.Paused ? "Бой остановлен."
                : !mail || Sender() != retained.Sender || SelectedAddress()?.Address != retained.Address || text.Text != retained.Text
                    ? "Черновик или адресаты изменились; бой остановлен." : null;
            if (interruption != null)
            {
                CancelMailBoundary();
                CancelCommunicationVoice();
                status.Text = interruption + " Текст остался в поле; письмо не отправлено.";
                RefreshControls();
                Validity();
                return;
            }
            if (!active.CanSave)
            {
                status.Text = $"Бой идёт · {HudClock(active.NowUs)} · {GroupState()}. Остановимся после цикла; письмо не отправлено.";
                return;
            }
            bool changed = senderSnapshot == null || !SameContext(senderSnapshot, active.View(retained.Sender));
            CancelMailBoundary();
            CancelCommunicationVoice();
            MailAddresses();
            Refresh();
            status.Text = SelectedAddress() == null ? $"Бой на паузе. Адрес «{retained.Address}» больше недоступен; выберите адрес явно. Текст остался в поле."
                : (changed ? "Вводные или полномочия отправителя изменились. " : "Бой на паузе. ") +
                    $"Проверьте отправителя «{retained.Sender}», адрес «{retained.Address}» и текст. Нажмите «Отправить письмо»; пока ничего не отправлено.";
            Validity();
            ShowStatus();
        }
        void ShowStatus() => Callable.From(() =>
        {
            if (Current()) contents.EnsureControlVisible(status);
        }).CallDeferred();
        void Validity()
        {
            if (!GodotObject.IsInstanceValid(dialog)) return;
            var reference = Targets().Where(id => eligible.First(a => a.Actor == id).Program == ProgramSpec.Reference).ToArray();
            feedback.Visible = !submitted && !mail && reference.Length > 0;
            fieldLabel.Text = mail ? "Текст письма" : !submitted && reference.Length > 0 ? "Текст · пример «Жди задачи»" : "Текст указания";
            if (feedback.Visible)
            {
                var roles = reference.Select(id => active.View(id).Brief.Role).Distinct().ToArray();
                var preview = ReferenceHints.Feedback(text.Text, active.Terrain, live: true,
                    directiveRole: roles.Length == 1 ? roles[0] : null);
                feedback.Text = preview.Text + (reference.Length < Targets().Length ? " Другие программы оценивают текст самостоятельно." : "");
                feedback.TooltipText = preview.Tooltip;
                feedback.AddThemeColorOverride("font_color", preview.Warning ? AtlasUi.Rust : Muted);
            }
            bool waiting = boundaryDraft != null;
            bool locked = submitted || waiting;
            text.Editable = !locked;
            instructionTab.Disabled = mailTab.Disabled = recipients.Disabled = sender.Disabled = address.Disabled = confirm.Disabled = locked;
            foreach (var (id, binding) in bindings)
                binding.Disabled = locked || recipientChecks.TryGetValue(id, out var pick) && !pick.ButtonPressed;
            foreach (var pick in recipientChecks.Values) pick.Disabled = locked;
            boundary.Visible = mail && !submitted && !active.Finished && (!active.CanSave || waiting);
            boundary.Text = waiting ? "Пауза сейчас" : "К моменту отправки";
            boundary.Disabled = !waiting && (!Current() || active.TechnicallyStopped || SelectedAddress() == null);
            boundary.TooltipText = "Бой продолжится до конца текущего цикла и встанет на паузу. Письмо нужно отправить отдельно.";
            dialog.GetOkButton().Disabled = locked || !Current() || active.Finished || active.TechnicallyStopped ||
                string.IsNullOrWhiteSpace(text.Text) || (mail ? SelectedAddress() == null || !active.CanSave : Targets().Length == 0 || routeRetargeted);
            string? contextProblem = !mail && !submitted ? draftProblem?.Invoke() : null;
            if (contextProblem != null)
            {
                dialog.GetOkButton().Disabled = true;
                status.Text = contextProblem + " Черновик сохранён; ничего не передано.";
            }
            bool invalidBinding = Targets().Any(id => bindings.TryGetValue(id, out var b) && b.IsItemDisabled(b.Selected));
            if (!mail && invalidBinding) dialog.GetOkButton().Disabled = true;
            personal.Disabled = !Current() || locked || invalidBinding;
            bool replaces = !mail && Targets().Any(id => snapshots.TryGetValue(id, out var before) && before.Brief.Directive != null);
            dialog.OkButtonText = mail ? "Отправить письмо" : Targets().Length > 1 ? $"Применить выбранным ({Targets().Length})"
                : replaces ? "Заменить указание" : "Дать указание";
            personal.Text = replaces ? "Устав, задачи, снятие…" : "Устав и задачи…";
            personal.TooltipText = replaces ? "Открыть личные вводные с этим черновиком. Там доступно явное «Снять указание». Пустой текст здесь ничего не снимает."
                : "Открыть личные вводные с этим текстом и привязкой. Черновик не будет передан.";
            dialog.GetOkButton().TooltipText = mail && !active.CanSave ? "Нажмите «К моменту отправки»: бой продолжится и сам встанет на паузу; текст и адрес сохранятся."
                : !mail && routeRetargeted ? "Подготовленный черновик относится к другому участнику. Верните исходного адресата."
                : string.IsNullOrWhiteSpace(text.Text) ? "Добавьте текст перед передачей." : "Передать выбранным адресатам один раз.";
        }
        bool SameContext(ActorView before, ActorView now) => before.Brief == now.Brief &&
            before.Controls.SequenceEqual(now.Controls) && before.Permissions.SequenceEqual(now.Permissions) &&
            before.Addresses.SequenceEqual(now.Addresses);
        void Submit()
        {
            CancelCommunicationVoice();
            if (submitted || boundaryDraft != null) return;
            if (!Current()) { status.Text = "Сеанс или представление изменились. Закройте окно и проверьте адресата. Ничего не передано."; Validity(); return; }
            if (!mail && draftProblem?.Invoke() is { } problem)
            {
                status.Text = problem + " Черновик сохранён; ничего не передано.";
                Validity();
                return;
            }
            if (string.IsNullOrWhiteSpace(text.Text)) { status.Text = "Добавьте текст перед передачей."; return; }
            if (!mail && Targets().Length == 0) { status.Text = "Отметьте адресатов. Ничего не передано."; Validity(); return; }
            if (!mail && routeRetargeted) { status.Text = "Верните адресата подготовленного черновика или откройте новое указание. Ничего не передано."; return; }
            if (mail)
            {
                if (Sender() is not { } id || SelectedAddress() is not { } target) return;
                if (senderSnapshot == null || !SameContext(senderSnapshot, active.View(id)))
                {
                    MailAddresses();
                    status.Text = "Роль, вводные или доступные адреса отправителя изменились. Текст сохранён; проверьте отправителя и адрес перед повторным нажатием.";
                    return;
                }
                try
                {
                    var result = active.SendPlayerMail(id, target.Address, text.Text, confirm: confirm.ButtonPressed);
                    if (!result.Accepted) { status.Text = "Письмо не принято к передаче. Отправитель может быть недоступен, адрес запрещён или очередь заполнена. Текст сохранён."; return; }
                    var evidence = active.SenderMailEvidence(id, result.Number!.Value);
                    var facts = new List<string>();
                    if (result.Partial) facts.Add("Принята только часть передачи группе");
                    if (evidence.Queued) facts.Add("В очереди отправителя");
                    if (evidence.Sending) facts.Add("Передаётся с устройства отправителя");
                    if (evidence.DeliveredLocally) facts.Add("Есть доставка на общем устройстве");
                    if (evidence.Acknowledged) facts.Add("Подтверждение получено по связи");
                    if (!evidence.DeliveredLocally && !evidence.Acknowledged) facts.Add("Доставка не подтверждена");
                    status.Text = $"Письмо №{result.Number}: " + string.Join(". ", facts) + ". Продолжите бой и проверьте события отправителя. Исполнение не подтверждено.";
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                { status.Text = error.Message + " Текст не потерян."; return; }
            }
            else
            {
                var targets = Targets().ToArray();
                if (targets.Any(id => !snapshots.TryGetValue(id, out var old) || !SameContext(old, active.View(id))))
                {
                    DirectiveDetails();
                    status.Text = "Вводные, роль или полномочия участников изменились. Текст сохранён; проверьте текущие указания и привязки перед повторным нажатием.";
                    return;
                }
                var results = new List<string>();
                int written = 0;
                foreach (string id in targets)
                {
                    try
                    {
                        string binding = bindings[id].GetItemMetadata(bindings[id].Selected).AsString();
                        active.SetDirective(id, new(text.Text, binding.Length == 0 ? null : binding));
                        var saved = active.View(id).Brief;
                        written++;
                        results.Add($"«{id}»: записано №{saved.DirectiveRevision}");
                        effects[id].Text = $"Записано указание №{saved.DirectiveRevision}. Получение программой ещё проверяется отдельно.";
                    }
                    catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                    {
                        results.Add($"«{id}»: не записано — {error.Message}");
                        effects[id].Text = "Не записано: " + error.Message;
                    }
                }
                string next = written == 0 ? "Указания не записаны. Проверьте результаты ниже."
                    : active.Paused ? "Закройте окно и продолжите бой. Указание попадёт в следующее решение, если останется в силе."
                    : "Указание попадёт в следующее решение, если останется в силе.";
                status.Text = next + (targets.Length > 1 || written == 0 ? "\n" + string.Join("\n", results) : "") +
                    (written > 0 ? targets.Length > 1 ? "\nОтветы проверьте в событиях участников. Выполнение наблюдайте отдельно."
                        : " Ответ проверьте в событиях участника; выполнение наблюдайте отдельно." : "");
            }
            submitted = true;
            if (mail) identity.Hide();
            Refresh();
            text.Editable = false;
            instructionTab.Disabled = mailTab.Disabled = recipients.Disabled = sender.Disabled = address.Disabled = confirm.Disabled = true;
            foreach (var binding in bindings.Values) binding.Disabled = true;
            foreach (var pick in recipientChecks.Values) pick.Disabled = true;
            personal.Visible = false;
            meaning.Hide();
            dialog.CancelButtonText = "Закрыть";
            Validity();
            ShowStatus();
        }
        void Personal()
        {
            if (Targets().Length != 1 || active != episode) return;
            string task = bindings[Targets()[0]].GetItemMetadata(bindings[Targets()[0]].Selected).AsString();
            var retained = new PlayerDirective(text.Text, task.Length == 0 ? null : task);
            CancelCommunicationVoice();
            dialog.EmitSignal(ConfirmationDialog.SignalName.Canceled);
            if (sheet != null) RemoveSheet();
            int index = Array.FindIndex(perspectives, a => a?.Actor == Targets()[0]);
            if (index < 0) return;
            ChangeRole(index);
            Refresh();
            ShowPersonalBriefing(retained);
        }
    }
}
