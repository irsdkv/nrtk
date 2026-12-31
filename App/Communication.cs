using Godot;

namespace Nrtk;

public partial class Battle
{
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
        var body = new VBoxContainer { CustomMinimumSize = new(548, 0) };
        body.AddThemeConstantOverride("separation", 6);
        var tabs = new HBoxContainer();
        tabs.AddThemeConstantOverride("separation", 8);
        body.AddChild(tabs);
        var instructionTab = AtlasUi.ActionButton("Указание игрока", () => { }, AtlasAction.Secondary);
        instructionTab.Name = "DirectiveMode";
        var mailTab = AtlasUi.ActionButton("Почта внутри игры", () => { }, AtlasAction.Secondary);
        mailTab.Name = "MailMode";
        tabs.AddChild(instructionTab);
        tabs.AddChild(mailTab);
        var audience = new VBoxContainer();
        audience.AddThemeConstantOverride("separation", 6);
        body.AddChild(audience);
        var identity = Label("", 15, AtlasUi.Teal, true);
        identity.Name = "CommunicationTarget";
        identity.MaxLinesVisible = 2;
        identity.MouseFilter = MouseFilterEnum.Pass;
        body.AddChild(identity);
        var fieldActions = new HBoxContainer { Name = "CommunicationFieldActions" };
        body.AddChild(fieldActions);
        var fieldLabel = Label("Текст указания", 15, Ink, true);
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
        text.AddThemeColorOverride("font_color", Ink);
        text.AddThemeColorOverride("caret_color", Teal);
        text.AddThemeFontOverride("font", AtlasUi.Body);
        text.AddThemeFontSizeOverride("font_size", 17);
        StyleTextSelection(text);
        body.AddChild(text);
        var feedback = Label("", 14, Muted);
        feedback.Name = "CommunicationFeedback";
        feedback.MaxLinesVisible = 3;
        feedback.MouseFilter = MouseFilterEnum.Pass;
        body.AddChild(feedback);
        var detailScroll = new ScrollContainer
        {
            Name = "RecipientDetails", CustomMinimumSize = new(548, 100),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        var details = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        details.AddThemeConstantOverride("separation", 9);
        detailScroll.AddChild(details);
        body.AddChild(detailScroll);
        AtlasUi.StyleDetails(detailScroll, "Текущие указания и привязки участников");
        var meaning = Label("", 14, Muted);
        body.AddChild(meaning);
        var status = Label("Ничего не передано. Проверьте адресатов и текст.", 15, Teal, true, 520);
        status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        status.Name = "CommunicationStatus";
        var statusScroll = new ScrollContainer
        {
            CustomMinimumSize = new(548, 54), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        statusScroll.AddChild(status);
        body.AddChild(statusScroll);
        AtlasUi.StyleDetails(statusScroll, "Результат передачи каждому участнику");
        var personal = AtlasUi.ActionButton("Устав и задачи…", () => { }, AtlasAction.Link);
        personal.Name = "PersonalBriefing";
        personal.TooltipText = "Открыть личные вводные с этим текстом и привязкой. Черновик не будет передан.";
        tabs.AddChild(personal);

        bool submitted = false;
        string instructionDraft = text.Text, mailDraft = "";
        var recipients = new OptionButton { Name = "DirectiveRecipients", FitToLongestItem = false, ClipText = true };
        foreach (var choice in choices) recipients.AddItem(choice.Label);
        if (choices.Count > 0) recipients.Select(first);
        var sender = new OptionButton { Name = "MailSender", FitToLongestItem = false, ClipText = true };
        foreach (var actor in visible) sender.AddItem($"{actor.Actor} · {Organization.RoleName(actor.Role)}");
        if (visible.Length > 0) sender.Select(Math.Max(0, Array.FindIndex(visible, a => a.Actor == perspective)));
        var address = new OptionButton { Name = "MailAddress", FitToLongestItem = false, ClipText = true };
        var confirm = new CheckBox { Name = "MailConfirmation", Text = "Запросить подтверждение по связи" };
        var snapshots = new Dictionary<string, ActorView>();
        var bindings = new Dictionary<string, OptionButton>();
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
        dialog.Canceled += () => { CancelCommunicationVoice(); if (active == episode) Refresh(); };
        dialog.TreeExiting += () => CancelCommunicationVoice();
        dialog.TreeExiting += () =>
        {
            foreach (var choice in new Control[] { recipients, sender, address, confirm })
                if (GodotObject.IsInstanceValid(choice) && choice.GetParent() == null) choice.QueueFree();
        };
        Mode(mail, initial: true);
        AtlasUi.ShowDialog(this, dialog, body, closeOnConfirm: false);
        AttachCommunicationVoice(fieldActions, text, () => Current() && !submitted && (mail || !routeRetargeted) && text.Editable &&
            (mail ? addresses.Length > 0 : Targets().Length > 0), TargetCaption,
            value => !mail && Targets().Length > 0 && Targets().All(id =>
                eligible.First(actor => actor.Actor == id).Program == ProgramSpec.Reference)
                ? RussianVoice.SuggestCommand(value) : null);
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
        string TargetCaption()
        {
            if (mail)
                return Sender() is not { } id ? "Текст письма · отправитель не выбран"
                    : addresses.Length == 0 ? $"Текст письма · от «{id}» · нет разрешённого адреса"
                    : $"Текст письма · от «{id}» → «{addresses[address.Selected].Address}»" +
                        (addresses[address.Selected].Group ? " · группа; состав фиксируется при отправке" : "");
            var targets = Targets();
            return targets.Length == 0 ? "Текст указания · никто не выбран"
                : targets.Length == 1 && !CustomAudience() ? $"Текст указания · участник «{targets[0]}»"
                : $"Текст указания · выбрано {targets.Length}: " + string.Join(", ", targets.Select(id => $"«{id}»"));
        }
        void AudienceChanged()
        {
            routeRetargeted = fixedAudience != null && (Targets().Length != fixedAudience.Length ||
                Targets().Any(id => !fixedAudience.Contains(id)));
            identity.Text = identity.TooltipText = TargetCaption();
            personal.Visible = !mail && Targets().Length == 1;
            status.Text = routeRetargeted ? "Черновик подготовлен для другого участника. Верните его адресата или откройте новое указание."
                : Targets().Length == 0 ? "Отметьте адресатов. Текст сохранён; ничего не передано."
                : "Адресаты изменены. Текст сохранён; проверьте указания и привязки.";
            Validity();
        }
        void Empty(Control parent)
        {
            foreach (var child in parent.GetChildren()) { parent.RemoveChild(child); child.QueueFree(); }
        }
        void AddChoice(string label, OptionButton choice, Control? parent = null, int width = 548)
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
            CancelCommunicationVoice();
            if (!initial) { if (mail) mailDraft = text.Text; else instructionDraft = text.Text; }
            if (!mail && next)
            {
                foreach (var (id, binding) in bindings)
                    taskBindings[id] = binding.GetItemMetadata(binding.Selected).AsString();
                bindings.Clear();
                recipientChecks.Clear();
            }
            mail = next;
            foreach (var choice in new Control[] { recipients, sender, address, confirm })
                if (choice.GetParent() != null) choice.GetParent().RemoveChild(choice);
            Empty(audience);
            AtlasUi.Paint(instructionTab, mail ? AtlasAction.Secondary : AtlasAction.Selected);
            AtlasUi.Paint(mailTab, mail ? AtlasAction.Selected : AtlasAction.Secondary);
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
                AddChoice("Отправитель внутри игры", sender, from, 268);
                AddChoice("Кому письмо", address, to, 268);
                MailAddresses();
                meaning.Text = "Письмо идёт по игровой связи. Отправка не означает доставку или исполнение; отсутствие ответа не означает отказ. Указание игрока не меняется.";
            }
            else
            {
                AddChoice("Кому указание игрока", recipients);
                DirectiveDetails();
                meaning.Text = "Заменяется временное указание; устав и уже принятые команды сохраняются. Получение программой и исполнение проверяются отдельно в событиях участника.";
            }
            dialog.OkButtonText = mail ? "Отправить письмо" : "Применить указание";
            status.Text = "Ничего не передано. Проверьте адресатов и текст.";
            if (mail && !active.CanSave) status.Text = "Письмо доступно между циклами решений. Закройте окно, продолжите бой и повторите отправку.";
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
            recipientChecks.Clear();
            identity.Text = identity.TooltipText = TargetCaption();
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
                    card.AddChild(pick);
                    recipientChecks[id] = pick;
                }
                else card.AddChild(Label($"{id} · {Organization.RoleName(actor.Brief.Role)}", 15, Teal, true, 520));
                card.AddChild(Label(current == null ? "Действующего указания нет."
                    : $"Заменит указание №{actor.Brief.DirectiveRevision}: «{current.Text}»" +
                        (current.TaskId == null ? " · без привязки" : $" · задача «{current.TaskId}»"), 14, Ink, width: 520));
                var binding = new OptionButton { Name = "Binding_" + id, FitToLongestItem = false, ClipText = true, CustomMinimumSize = new(520, 34) };
                binding.AddItem("Новое указание: без привязки к задаче");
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
                        AudienceChanged();
                    };
                }
            }
            personal.Visible = Targets().Length == 1;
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
                address.Select(Math.Max(0, Array.FindIndex(addresses, a => a.Address == previous)));
            }
            details.AddChild(confirm);
            details.AddChild(Label("Подтверждение тоже передаётся по игровой связи. Оно подтверждает получение письма, а не исполнение текста.", 14, Muted, width: 520));
            MailIdentity();
        }
        void MailIdentity()
        {
            identity.Text = identity.TooltipText = TargetCaption();
        }
        void Validity()
        {
            if (!GodotObject.IsInstanceValid(dialog)) return;
            var reference = Targets().Where(id => eligible.First(a => a.Actor == id).Program == ProgramSpec.Reference).ToArray();
            feedback.Visible = !mail && reference.Length > 0;
            fieldLabel.Text = mail ? "Текст письма" : reference.Length > 0 ? "Текст указания · пример «Жди задачи»" : "Текст указания";
            if (feedback.Visible)
            {
                var roles = reference.Select(id => active.View(id).Brief.Role).Distinct().ToArray();
                var preview = ReferenceHints.Feedback(text.Text, active.Terrain, live: true,
                    directiveRole: roles.Length == 1 ? roles[0] : null);
                feedback.Text = preview.Text + (reference.Length < Targets().Length ? " Другие программы оценивают текст самостоятельно." : "");
                feedback.TooltipText = preview.Tooltip;
                feedback.AddThemeColorOverride("font_color", preview.Warning ? AtlasUi.Rust : Muted);
            }
            dialog.GetOkButton().Disabled = submitted || !Current() || active.Finished || active.TechnicallyStopped ||
                string.IsNullOrWhiteSpace(text.Text) || (mail ? addresses.Length == 0 || !active.CanSave : Targets().Length == 0 || routeRetargeted);
            string? contextProblem = !mail && !submitted ? draftProblem?.Invoke() : null;
            if (contextProblem != null)
            {
                dialog.GetOkButton().Disabled = true;
                status.Text = contextProblem + " Черновик сохранён; ничего не передано.";
            }
            bool invalidBinding = Targets().Any(id => bindings.TryGetValue(id, out var b) && b.IsItemDisabled(b.Selected));
            if (!mail && invalidBinding) dialog.GetOkButton().Disabled = true;
            personal.Disabled = !Current() || submitted || invalidBinding;
            dialog.GetOkButton().TooltipText = mail && !active.CanSave ? "Отправка доступна между циклами решений. Продолжите бой и откройте почту снова."
                : !mail && routeRetargeted ? "Подготовленный черновик относится к другому участнику. Верните исходного адресата."
                : string.IsNullOrWhiteSpace(text.Text) ? "Добавьте текст перед передачей." : "Передать выбранным адресатам один раз.";
        }
        bool SameContext(ActorView before, ActorView now) => before.Brief == now.Brief &&
            before.Controls.SequenceEqual(now.Controls) && before.Permissions.SequenceEqual(now.Permissions) &&
            before.Addresses.SequenceEqual(now.Addresses);
        void Submit()
        {
            CancelCommunicationVoice();
            if (submitted) return;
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
                if (Sender() is not { } id || addresses.Length == 0) return;
                if (senderSnapshot == null || !SameContext(senderSnapshot, active.View(id)))
                {
                    MailAddresses();
                    status.Text = "Роль, вводные или доступные адреса отправителя изменились. Текст сохранён; проверьте отправителя и адрес перед повторным нажатием.";
                    return;
                }
                try
                {
                    var result = active.SendPlayerMail(id, addresses[address.Selected].Address, text.Text, confirm: confirm.ButtonPressed);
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
                foreach (string id in targets)
                {
                    try
                    {
                        string binding = bindings[id].GetItemMetadata(bindings[id].Selected).AsString();
                        active.SetDirective(id, new(text.Text, binding.Length == 0 ? null : binding));
                        results.Add($"«{id}»: записано №{active.View(id).Brief.DirectiveRevision}");
                    }
                    catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                    { results.Add($"«{id}»: не записано — {error.Message}"); }
                }
                status.Text = string.Join("\n", results) + "\nПолучение программой и исполнение проверяются отдельно в событиях участника.";
            }
            submitted = true;
            Refresh();
            text.Editable = false;
            instructionTab.Disabled = mailTab.Disabled = recipients.Disabled = sender.Disabled = address.Disabled = confirm.Disabled = true;
            foreach (var binding in bindings.Values) binding.Disabled = true;
            foreach (var pick in recipientChecks.Values) pick.Disabled = true;
            personal.Visible = false;
            dialog.CancelButtonText = "Закрыть";
            Validity();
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
