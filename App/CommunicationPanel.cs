using Godot;

namespace Nrtk;

public partial class Battle
{
    // Owns only the mounted draft and presentation; the existing episode remains the admission authority.
    private sealed class CommunicationPane
    {
        private enum Page { Editor, Recipients, Senders, Addresses, Details, Binding, Hints }
        private readonly Battle owner;
        private readonly BattleCommunicationPanel panel;
        private readonly bool mail;
        public readonly TextEdit Field;
        private readonly Control body;
        private readonly ScrollContainer scroll;
        private readonly VBoxContainer content;
        private readonly Button apply;
        private Episode active = null!;
        private string[] audience = [];
        private string? sender, address, bindingActor;
        private readonly Dictionary<string, ActorView> snapshots = [];
        private readonly Dictionary<string, string?> bindings = [];
        private readonly Dictionary<string, string> previousAddresses = [];
        private ActorView? senderSnapshot;
        private string baseline = "", status = "";
        private string? problem;
        private bool loading, submitted, audienceEdited, removalArmed;
        private Page page;
        private string[]? fixedAudience;
        private Func<string?>? draftProblem;
        private (string Sender, string Address, string Text, bool Confirm)? waiting;
        private readonly CheckBox confirmation;
        private string? lastProblem;
        private (string Target, string Text, string[] Actors)? receipt;
        private Label? audienceLabel;
        private (bool Available, string? Side) draftScope;
        private PlayerMessageKind playerKind = PlayerMessageKind.Instruction;
        private PlayerInstructionDuration playerDuration = PlayerInstructionDuration.Once;
        private long? playerReceipt;
        private string playerReceiptText = "";
        private bool TerraInput => !mail && active.Scenario.Actors.Any(a => TerraGame.IsTerra(a.Program));

        public CommunicationPane(Battle owner, BattleCommunicationPanel panel, bool mail)
        {
            this.owner = owner; this.panel = panel; this.mail = mail;
            Field = BattleCommunicationPanel.CreateField(mail ? "MailText" : "CommunicationText");
            Field.PlaceholderText = mail ? "Текст письма…" : "Текст указания…";
            body = new Control { Name = mail ? "MailBody" : "DirectiveBody" };
            scroll = new ScrollContainer { Name = mail ? "MailContents" : "DirectiveContents", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
            content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            content.AddThemeConstantOverride("separation", 4);
            scroll.AddChild(content); body.AddChild(scroll);
            scroll.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            apply = AtlasUi.ActionButton("", PrimaryAction, AtlasAction.Primary);
            apply.Name = mail ? "MailSubmit" : "DirectiveSubmit";
            apply.AddThemeFontSizeOverride("font_size", 14);
            confirmation = new CheckBox { Name = "MailConfirmation", Text = "Запросить подтверждение получения", CustomMinimumSize = new(0, 32) };
            AtlasUi.Paint(confirmation, AtlasAction.Choice, 4);
            panel.AddChild(Field); panel.AddChild(body); panel.AddChild(apply); panel.AddChild(confirmation); confirmation.Hide();
            Field.FocusEntered += () => { if (!loading) owner.SetBattleInputMode(mail ? BattleInputMode.Mail : BattleInputMode.Directive); };
            Field.TextChanged += Edited;
            Field.TextSet += Edited;
            BindTextSubmit(Field, apply, () => !submitted && !owner.battleInputReviewActive &&
                panel.Mode == (mail ? BattleInputMode.Mail : BattleInputMode.Directive));
            panel.TreeExiting += () => CancelBoundary();
        }

        public bool Busy => waiting != null || fixedAudience != null || audienceEdited || removalArmed ||
            !submitted && Field.Text != baseline || problem != null && Field.Text.Length > 0;
        public bool SupportsReference => !mail && audience.Length > 0 && audience.All(id => Profile(id)?.Program == ProgramSpec.Reference);
        public bool CurrentForVoice => active == owner.episode && !submitted && waiting == null && !removalArmed &&
            Field.Editable && Scope.Available && (!Unaddressed || Scope == draftScope) && ContextProblem() == null;
        private ActorProfile? Profile(string id) => active.Scenario.Actors.FirstOrDefault(a => a.Actor == id);
        private bool Unaddressed => mail ? sender == null : audience.Length == 0;
        private (bool Available, string? Side) Scope
        {
            get
            {
                if (active.PlayerSide is { } side) return (true, side);
                if (owner.view == null) return (true, null);
                var perspective = Profile(owner.view.Actor);
                return (perspective != null, perspective?.Side);
            }
        }
        private ActorProfile[] Allowed
        {
            get
            {
                var scope = Scope;
                return scope.Available ? active.Scenario.Actors.Where(a =>
                    (scope.Side == null || a.Side == scope.Side) && (!TerraInput || a.Role == ActorRole.Commander)).ToArray() : [];
            }
        }
        private bool Authorized(string id) => Allowed.Any(a => a.Actor == id);
        private bool SenderAllowed => sender != null && Authorized(sender);
        private MailAddress[] Addresses => SenderAllowed ? active.View(sender!).Addresses.Where(a => a.CanSend).ToArray() : [];
        private MailAddress? SelectedAddress() => Addresses.FirstOrDefault(a => a.Address == address);
        public string ShortTarget => mail ? sender == null ? "выберите отправителя" : address == null ? sender + " → выберите адрес" : sender + " → " + address
            : audience.Length == 0 ? "выберите получателя" : string.Join(", ", audience);
        public string ActionCaption => TerraInput ? "Командир → " + ShortTarget + " ▾" :
            mail ? sender == null ? "Почта · выбрать отправителя" : "Почта · " + ShortTarget + " ▾" :
            audience.Length == 0 ? "Указание · выбрать получателя" : "Указание → " +
            (audience.Length > 1 ? $"выбрано {audience.Length}" : ShortTarget) + " · сменить";
        public string ObservationCaption
        {
            get
            {
                if (mail || audience.Length == 0) return "";
                if (owner.roster.Length > 0 && audience.Length == 1 && snapshots.TryGetValue(audience[0], out var actor) &&
                    actor.Controls.Any(c => c.Actor == audience[0]) && !actor.Controls.Any(c => c.Actor == audience[0] && c.Vehicle == owner.Selected.Vehicle))
                    return "Смотрите: " + owner.Selected.Vehicle;
                return !audience.Contains(owner.view?.Actor) ? "Сведения: " + (owner.view?.Actor ?? "Исследователь") : "";
            }
        }
        public string Target => TerraInput ? Episode.PlayerMessageLabel(playerKind) + " · " + ShortTarget :
            mail ? sender == null ? "Текст письма · отправитель не выбран" :
            $"Текст письма · от «{sender}» → «{address ?? "адрес не выбран"}»" + (SelectedAddress()?.Group == true ? " · группа; состав фиксируется при отправке" : "")
            : "Текст указания · " + (audience.Length == 0 ? "никто не выбран" : string.Join(", ", audience.Select(a => $"«{a}»")));

        public void Initialize()
        {
            CancelBoundary();
            active = owner.episode;
            draftScope = Scope;
            audience = []; sender = address = null; snapshots.Clear(); bindings.Clear(); previousAddresses.Clear(); receipt = null;
            fixedAudience = null; draftProblem = null; waiting = null; submitted = audienceEdited = removalArmed = false;
            problem = lastProblem = null; page = Page.Editor;
            playerReceipt = null; playerReceiptText = "";
            string? id = TerraInput ? Allowed.FirstOrDefault(a => a.Role == ActorRole.Commander)?.Actor : owner.view?.Actor;
            if (mail)
            {
                if (id != null && Authorized(id)) SelectSender(id);
                SetText("");
            }
            else if (id != null && Authorized(id) && Profile(id)!.Program.AcceptsText)
            {
                audience = [id]; Capture(id);
                SetText(TerraInput ? "" : snapshots[id].Brief.Directive?.Text ?? "");
            }
            else SetText("");
            baseline = Field.Text; Field.ClearUndoHistory();
            status = "Черновик · ещё не передан.";
            Render();
        }

        private void SetText(string value)
        {
            loading = true;
            Field.Text = value;
            loading = false;
        }
        private void Capture(string id)
        {
            var snapshot = active.View(id);
            snapshots[id] = snapshot;
            bindings[id] = snapshot.Brief.Directive?.TaskId;
        }
        private void SelectSender(string id)
        {
            sender = id;
            senderSnapshot = active.View(id);
            var known = Addresses;
            address = previousAddresses.TryGetValue(id, out var previous) ? known.FirstOrDefault(a => a.Address == previous)?.Address : known.FirstOrDefault()?.Address;
        }

        public bool Open(string? draft, string? recipient, Func<string?>? validity, string[]? initialAudience, string? initialMailAddress)
        {
            Refresh();
            string[]? requested = initialAudience ?? (recipient == null ? null : [recipient]);
            bool injection = draft != null || requested != null || initialMailAddress != null;
            if (injection && (Busy || owner.battleInputReviewActive))
            {
                status = "Есть непереданный черновик. Он сохранён. Сначала передайте его или нажмите «Новый черновик».";
                Render(); return false;
            }
            if (mail)
            {
                if (initialMailAddress != null)
                {
                    string? id = owner.view?.Actor;
                    if (id == null || !Authorized(id) || !active.View(id).Addresses.Any(a => a.CanSend && a.Address == initialMailAddress))
                    { status = "Этот адрес недоступен выбранному отправителю. Выберите разрешённый адрес в панели."; Render(); return false; }
                    SelectSender(id); address = initialMailAddress; previousAddresses[id] = address;
                }
                if (submitted) NewDraft();
            }
            else
            {
                if (TerraInput && requested != null && requested.Any(id => !Allowed.Any(a => a.Actor == id)))
                { status = "В Terra обращайтесь к командиру стороны. Выберите его явно; текст не передан."; Render(); return false; }
                if (draft != null && requested == null && !TerraInput && owner.view?.Actor is { } actor) requested = [actor];
                if (requested != null && (requested.Length == 0 || requested.Distinct(StringComparer.Ordinal).Count() != requested.Length ||
                    requested.Any(id => !Authorized(id) || Profile(id)?.Program.AcceptsText != true)))
                { status = "Указание недоступно этим участникам. Выберите получателей в панели; ничего не передано."; Render(); return false; }
                if (requested != null)
                {
                    audience = requested.ToArray(); snapshots.Clear(); bindings.Clear();
                    foreach (string id in audience) Capture(id);
                }
                else if (submitted) NewDraft();
                if (draft != null) { SetText(draft); baseline = ""; fixedAudience = audience.ToArray(); draftProblem = validity; }
                else if (!Busy && requested is { Length: 1 }) { SetText(TerraInput ? "" : snapshots[requested[0]].Brief.Directive?.Text ?? ""); baseline = Field.Text; }
            }
            submitted = false; removalArmed = false; page = Page.Editor;
            status = "Черновик · ещё не передан.";
            Render();
            return true;
        }

        public void ChooseAudience() { if (submitted) NewDraft(); page = mail ? Page.Senders : Page.Recipients; Render(); }
        public void ShowEditor() { if (page != Page.Editor) { page = Page.Editor; Render(); panel.Layout(); } }
        private void Edited()
        {
            if (loading) return;
            owner.CancelCommunicationVoice();
            removalArmed = false;
            Render(); panel.Layout();
        }
        public bool CanPrepareNext => submitted && NextDraftProblem() == null;
        public bool PrepareForVoice() => !submitted || PrepareNextDraft();

        private string? NextDraftProblem()
        {
            if (active != owner.episode || active.Finished || active.TechnicallyStopped)
                return "Сеанс завершён или изменился. Новый ввод недоступен.";
            if (owner.battleInputReviewActive || waiting != null)
                return "Сначала завершите текущий ввод или ожидание отправки.";
            if (Field.Text != baseline)
                return "Текст изменился. Проверьте его вручную перед новым вводом.";
            if (mail)
            {
                if (!SenderAllowed) return "Выберите доступного отправителя явно.";
                if (SelectedAddress() == null) return "Прежний адрес недоступен. Выберите разрешённый адрес явно.";
            }
            else if (audience.Length == 0 || audience.Any(id => !Authorized(id) || Profile(id)?.Program.AcceptsText != true))
                return "Прежние получатели недоступны. Выберите участников явно.";
            return null;
        }

        private bool PrepareNextDraft()
        {
            if (NextDraftProblem() is { } error)
            {
                status = error;
                page = mail ? Page.Senders : Page.Recipients;
                Render(); panel.Layout();
                return false;
            }
            NewDraft();
            return true;
        }

        private void NewDraft()
        {
            owner.CancelCommunicationVoice(); CancelBoundary();
            submitted = audienceEdited = removalArmed = false; fixedAudience = null; draftProblem = null;
            snapshots.Clear(); bindings.Clear();
            if (mail)
            {
                string? previousAddress = address;
                if (SenderAllowed) SelectSender(sender!);
                address = previousAddress;
                SetText("");
            }
            else
            {
                audience = audience.Where(id => Authorized(id) && Profile(id)?.Program.AcceptsText == true).ToArray();
                foreach (string id in audience) Capture(id);
                SetText(!TerraInput && audience.Length == 1 ? snapshots[audience[0]].Brief.Directive?.Text ?? "" : "");
            }
            draftScope = Scope;
            baseline = Field.Text; problem = null; status = "Новый черновик · ещё не передан."; page = Page.Editor; Render(); owner.Refresh();
        }

        public void Refresh()
        {
            if (active != owner.episode) return;
            if (TerraInput && submitted && audience.Length == 1 && playerReceipt is { } number)
            {
                var message = active.PlayerMessages(audience[0]).FirstOrDefault(m => m.Number == number);
                string next = message == null ? "" : PlayerReceipt(message);
                if (next != playerReceiptText) { playerReceiptText = next; status = next; Render(); }
            }
            if (receipt is { } previous && previous.Actors.Any(id => !Authorized(id))) { receipt = null; Render(); }
            if (Unaddressed && draftScope != Scope)
            {
                owner.CancelCommunicationVoice(); CancelBoundary();
                SetText(""); Field.ClearUndoHistory(); baseline = "";
                snapshots.Clear(); bindings.Clear(); previousAddresses.Clear(); senderSnapshot = null;
                fixedAudience = null; draftProblem = null; submitted = audienceEdited = removalArmed = false;
                draftScope = Scope; problem = lastProblem = null;
                status = "Сведения изменились. Черновик без адресата очищен. Выберите адресата явно.";
                page = Page.Editor; Render();
            }
            bool restricted = mail ? sender != null && !Authorized(sender) : audience.Any(id => !Authorized(id));
            if (restricted)
            {
                owner.CancelCommunicationVoice(); CancelBoundary();
                SetText(""); Field.ClearUndoHistory(); baseline = ""; audience = []; sender = address = null; senderSnapshot = null;
                snapshots.Clear(); bindings.Clear(); fixedAudience = null; draftProblem = null; receipt = null;
                submitted = audienceEdited = removalArmed = false; draftScope = Scope;
                status = "Доступ к прежнему адресату изменился. Его текст и сведения скрыты. Выберите доступного участника.";
                page = mail ? Page.Senders : Page.Recipients; Render();
            }
            problem = ContextProblem();
            if (problem != lastProblem)
            {
                if (problem != null) owner.CancelCommunicationVoice();
                lastProblem = problem; Render();
            }
            UpdateApply();
        }

        private static bool SameContext(ActorView before, ActorView now) => before.Brief == now.Brief &&
            before.Controls.SequenceEqual(now.Controls) && before.Permissions.SequenceEqual(now.Permissions) && before.Addresses.SequenceEqual(now.Addresses);
        private string? ContextProblem()
        {
            if (active != owner.episode) return "Сеанс изменился.";
            if (active.Finished || active.TechnicallyStopped) return "Бой завершён или прерван. Передача недоступна.";
            if (submitted) return null;
            if (mail)
            {
                if (sender != null && (!Authorized(sender) || senderSnapshot == null || !SameContext(senderSnapshot, active.View(sender))))
                    return "Вводные или полномочия отправителя изменились. Проверьте отправителя и разрешённый адрес.";
            }
            else
            {
                if (audience.Any(id => !Authorized(id) || !snapshots.TryGetValue(id, out var saved) ||
                    !TerraInput && !SameContext(saved, active.View(id))))
                    return "Указание, задача, роль или полномочия участника изменились. Проверьте изменения перед передачей.";
                if (fixedAudience != null && !audience.SequenceEqual(fixedAudience)) return "Этот черновик подготовлен для другого адресата. Верните выбранных участников.";
                if (draftProblem?.Invoke() is { } routeError) return routeError;
                if (!TerraInput && audience.Any(id => bindings.TryGetValue(id, out var task) && task != null && !active.View(id).Brief.Tasks.Any(t => t.Id == task && t.State == TaskState.Active)))
                    return "Привязанная задача больше не действует. Выберите привязку явно.";
            }
            return null;
        }
        private void Recheck()
        {
            owner.CancelCommunicationVoice();
            if (mail) { if (SenderAllowed) SelectSender(sender!); }
            else foreach (string id in audience) snapshots[id] = active.View(id);
            problem = ContextProblem(); status = problem ?? "Текущие вводные показаны. Проверьте текст и подтвердите передачу.";
            Render();
        }

        public void Layout(float width, bool expanded, bool visible, bool voiceStatus = false)
        {
            bool editor = page == Page.Editor;
            Field.Visible = visible && (!expanded || editor);
            Field.Position = expanded ? new(8, 88) : new(92, 34);
            Field.Size = expanded ? new(width - 16, BattleCommunicationPanel.ExpandedFieldHeight(Field)) : new(Math.Max(200, width - 100), 30);
            BattleCommunicationPanel.FitField(Field, expanded);
            body.Visible = visible && expanded && !voiceStatus;
            body.Position = expanded ? new(8, editor ? 92 + BattleCommunicationPanel.ExpandedFieldHeight(Field) : 88) : new(8, 56);
            body.Size = new(width - 16, editor ? 166 - BattleCommunicationPanel.ExpandedFieldHeight(Field) : 170);
            apply.Visible = visible && expanded;
            apply.Position = new(8, 262); apply.Size = new(width - 16, 32);
            if (audienceLabel != null)
                audienceLabel.Visible = !mail && audience.Length > 1 ||
                    AtlasUi.Bold.GetStringSize(ActionCaption, fontSize: 13).X + 12 > width - 100;
            UpdateApply();
        }
        private void UpdateApply()
        {
            bool locked = submitted || waiting != null;
            Field.Editable = !locked && active == owner.episode && !active.Finished && !active.TechnicallyStopped;
            confirmation.Disabled = locked;
            if (submitted)
            {
                apply.Text = TerraInput ? "Новое обращение" : mail ? "Новое письмо" : "Изменить указание";
                apply.Disabled = owner.battleInputReviewActive || active != owner.episode || active.Finished || active.TechnicallyStopped;
                return;
            }
            bool prepare = mail && !active.CanSave;
            bool replaces = audience.Any(id => snapshots.TryGetValue(id, out var actor) && !string.IsNullOrWhiteSpace(actor.Brief.Directive?.Text));
            apply.Disabled = owner.battleInputReviewActive || active != owner.episode || active.Finished || active.TechnicallyStopped ||
                (waiting == null && (submitted || ContextProblem() != null ||
                    (!prepare && !removalArmed && string.IsNullOrWhiteSpace(Field.Text)) ||
                    (mail ? !SenderAllowed || SelectedAddress() == null : audience.Length == 0 || removalArmed && audience.Length != 1)));
            apply.Text = mail ? waiting != null ? "Пауза сейчас" : prepare ? "К моменту отправки" : "Отправить письмо"
                : removalArmed ? "Подтвердить снятие указания" : audience.Length > 1
                    ? replaces ? $"Заменить целиком ({audience.Length})" : $"Применить выбранным ({audience.Length})"
                : replaces ? "Заменить указание целиком" : "Дать указание";
            if (TerraInput) apply.Text = "Передать: " + Episode.PlayerMessageLabel(playerKind).ToLowerInvariant();
            if (mail && sender == null) apply.Text = "Нужен отправитель";
            else if (mail && SelectedAddress() == null) apply.Text = "Нужен адрес";
            else if (!mail && audience.Length == 0) apply.Text = "Нужен получатель";
        }
        private void PrimaryAction()
        {
            if (owner.battleInputReviewActive) return;
            if (submitted)
            {
                if (PrepareNextDraft()) Field.GrabFocus();
                return;
            }
            if (mail && !submitted && (waiting != null || !active.CanSave)) ReachBoundary();
            else Submit();
        }

        private void Render()
        {
            audienceLabel = null;
            foreach (var child in content.GetChildren())
            {
                content.RemoveChild(child);
                if (child == confirmation) { panel.AddChild(confirmation); confirmation.Hide(); }
                else child.QueueFree();
            }
            if (page == Page.Editor)
                audienceLabel = Note(mail ? $"От: {sender ?? "не выбран"} → {address ?? "адрес не выбран"}" : "Кому: " + string.Join(", ", audience),
                AtlasUi.Ink, true, "CommunicationAudience");
            string? context = ContextProblem();
            if (context != null)
            {
                Note(context, AtlasUi.Rust);
                if (!active.Finished && !active.TechnicallyStopped) Button("Проверить текущие вводные", Recheck);
            }
            if (status.Length > 0) Note(status, AtlasUi.Teal, true, "CommunicationStatus");
            if (page != Page.Editor) Button("← К тексту", () =>
            {
                ShowEditor();
                if (Field.Editable) Field.GrabFocus();
            });
            switch (page)
            {
                case Page.Recipients: Recipients(); break;
                case Page.Senders: Senders(); break;
                case Page.Addresses: AddressChoices(); break;
                case Page.Binding: BindingChoices(); break;
                case Page.Details: Details(); break;
                case Page.Hints: Hints(); break;
                default: Editor(); break;
            }
            UpdateApply();
        }
        private void Editor()
        {
            if (TerraInput) { TerraEditor(); return; }
            if (mail)
            {
                if (!submitted) { confirmation.GetParent()?.RemoveChild(confirmation); content.AddChild(confirmation); confirmation.Show(); Button("Отправитель и адрес…", () => { page = Page.Senders; Render(); panel.Layout(); }); }
                Note("Почта идёт по игровой связи; доставка и исполнение проверяются отдельно.", AtlasUi.Muted);
                if (!submitted && !active.CanSave) Note("Бой продолжится и сам встанет на паузу. Затем проверьте текст и нажмите «Отправить письмо».", AtlasUi.Muted);
            }
            else
            {
                if (SupportsReference && !submitted)
                {
                    Button("Поддерживаемые фразы · добавить к тексту", () => { page = Page.Hints; Render(); panel.Layout(); });
                    var roles = audience.Select(id => active.View(id).Brief.Role).Distinct().ToArray();
                    var feedback = ReferenceHints.Feedback(Field.Text, active.Terrain, live: true, directiveRole: roles.Length == 1 ? roles[0] : null);
                    var hint = Note(feedback.Text, feedback.Warning ? AtlasUi.Rust : AtlasUi.Muted, false, "CommunicationFeedback");
                    hint.TooltipText = feedback.Tooltip;
                }
                Button("Получатели, текущее указание и задачи…", () => { page = Page.Details; Render(); panel.Layout(); });
                if (!submitted && audience.Length == 1 && owner.view?.Actor != audience[0])
                {
                    Note($"Смотрите сведения «{owner.view?.Actor ?? "Исследователь"}». Указание по-прежнему получит «{audience[0]}».", AtlasUi.Teal);
                    Button("Сменить получателя явно…", ChooseAudience);
                }
            }
            if (!submitted && Busy) Button("Новый черновик · сбросить этот текст", NewDraft);
            if (!submitted && receipt is { } previous && previous.Actors.All(Authorized))
            {
                Note((mail ? "Предыдущее письмо · " : "Предыдущее указание · ") + previous.Target,
                    AtlasUi.Muted, true, "CommunicationReceiptTarget");
                Note(previous.Text, AtlasUi.Muted, false, "CommunicationReceipt");
            }
        }
        private void Recipients()
        {
            Note(TerraInput ? "Выберите командира. Исследователь может отдельно обратиться к каждой стороне; игрок — только к своей." :
                "Отметьте только нужных участников. Неотмеченные сохранят свои указания.", AtlasUi.Muted);
            foreach (var actor in Allowed.Where(a => a.Program.AcceptsText))
            {
                var pick = new CheckBox { Name = "Recipient_" + actor.Actor, Text = actor.Actor + " · " + Organization.RoleName(active.View(actor.Actor).Brief.Role), ButtonPressed = audience.Contains(actor.Actor), CustomMinimumSize = new(0, 32), ClipText = true };
                AtlasUi.Paint(pick, AtlasAction.Choice, 4); pick.TooltipText = pick.Text;
                pick.Toggled += chosen =>
                {
                    owner.CancelCommunicationVoice();
                    audience = chosen ? TerraInput ? [actor.Actor] : audience.Append(actor.Actor).ToArray() : audience.Where(id => id != actor.Actor).ToArray();
                    if (chosen) Capture(actor.Actor);
                    if (audience.Length == 0) draftScope = Scope;
                    audienceEdited = true; removalArmed = false;
                    status = "Адресаты изменены. Текст сохранён; проверьте замену и привязки.";
                    Render(); panel.Layout();
                };
                content.AddChild(pick);
            }
        }

        private void TerraEditor()
        {
            Field.PlaceholderText = Episode.PlayerMessageLabel(playerKind) + " командиру…";
            Note((active.PlayerSide == null ? "Исследователь" : "Игрок · " + TeamPresentation.Name(active.PlayerSide)) +
                " → " + ShortTarget, AtlasUi.Teal, true, "PlayerCommandRecipient");
            int standing = audience.Sum(actor => active.PlayerInstructions(actor)
                .Count(m => m.Duration == PlayerInstructionDuration.UntilCancelled));
            if (standing > 0) Note($"Действуют указания до отмены: {standing}. История и отмена — ниже.", AtlasUi.Muted);
            if (!submitted)
            {
                var kinds = new HBoxContainer { Name = "PlayerMessageKinds" };
                kinds.AddThemeConstantOverride("separation", 3);
                foreach (var kind in Enum.GetValues<PlayerMessageKind>())
                {
                    var button = AtlasUi.ActionButton(Episode.PlayerMessageLabel(kind), () =>
                    {
                        owner.CancelCommunicationVoice(); playerKind = kind; Render(); panel.Layout();
                    }, playerKind == kind ? AtlasAction.Selected : AtlasAction.Secondary);
                    button.Name = "PlayerMessageKind_" + kind;
                    button.AddThemeFontSizeOverride("font_size", 12);
                    button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                    button.Disabled = owner.battleInputReviewActive;
                    kinds.AddChild(button);
                }
                content.AddChild(kinds);
                if (playerKind == PlayerMessageKind.Instruction)
                {
                    var duration = new OptionButton { Name = "PlayerInstructionDuration" };
                    AtlasUi.StyleChoice(duration);
                    duration.AddItem("Разовое · учесть в ближайшем решении");
                    duration.AddItem("До отмены · сохранять в следующих решениях");
                    duration.Select((int)playerDuration);
                    duration.Disabled = owner.battleInputReviewActive;
                    duration.ItemSelected += value => { owner.CancelCommunicationVoice(); playerDuration = (PlayerInstructionDuration)value; };
                    content.AddChild(duration);
                }
                Note(playerKind == PlayerMessageKind.Instruction
                    ? "Высший приоритет для командира. Уже отправленные поручения меняются новым сообщением по игровой связи."
                    : "Командир ответит в следующем решении. Действующие указания сохраняются.", AtlasUi.Muted);
            }
            Button("Указания, ответы и отмена…", () => { page = Page.Details; Render(); panel.Layout(); }, "PlayerMessageHistory");
            if (active.PlayerSide == null) Button("Выбрать сторону и командира…", ChooseAudience);
            if (!submitted && Busy) Button("Новый черновик · сбросить этот текст", NewDraft);
        }

        private void TerraHistory()
        {
            Button("Выбрать командира…", () => { page = Page.Recipients; Render(); panel.Layout(); });
            foreach (string actor in audience)
            {
                Note(actor, AtlasUi.Teal, true);
                var messages = active.PlayerMessages(actor);
                if (messages.Length == 0) Note("Обращений нет. Командир действует самостоятельно.", AtlasUi.Muted);
                foreach (var message in messages.Reverse())
                {
                    Note(PlayerReceipt(message) + "\n«" + message.Text + "»", AtlasUi.Ink, false,
                        "PlayerMessage_" + message.Number);
                    if (!active.Finished && message.Kind == PlayerMessageKind.Instruction &&
                        message.State != PlayerMessageState.Cancelled &&
                        (message.Duration == PlayerInstructionDuration.UntilCancelled || message.State == PlayerMessageState.Pending))
                        Button($"Отменить указание №{message.Number}", () =>
                        {
                            owner.CancelCommunicationVoice();
                            try { active.CancelPlayerMessage(actor, message.Number); status = "Отмена записана. Командир пересмотрит ещё не отправленные намерения."; }
                            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { status = error.Message; }
                            Render(); owner.Refresh();
                        }, "CancelPlayerMessage_" + message.Number);
                }
            }
            Note("Ответ командира описывает принятое им решение. Доставку, допуск и выполнение поручений подтверждают отдельные события.", AtlasUi.Muted);
        }

        private static string PlayerReceipt(PlayerMessage message)
        {
            string state = message.State switch
            {
                PlayerMessageState.Pending => "Записано · ожидает решения командира",
                PlayerMessageState.Considered => "Учтено командиром",
                PlayerMessageState.Blocked => "Командир сообщил о препятствии",
                _ => "Отменено"
            };
            return $"{Episode.PlayerMessageLabel(message.Kind)} №{message.Number} · редакция {message.Revision}\n{state}" +
                (message.Kind == PlayerMessageKind.Instruction && message.Duration == PlayerInstructionDuration.UntilCancelled &&
                    message.State != PlayerMessageState.Cancelled ? " · действует до отмены" : "") +
                (message.State == PlayerMessageState.Cancelled ? "\nОтмена записана для пересмотра командиром." :
                    message.Response == null ? "\nПродолжите бой, чтобы получить ответ." : "\nОтвет командира: " + message.Response);
        }
        private void Senders()
        {
            Note("Письмо будет отправлено от имени выбранного участника.", AtlasUi.Muted);
            foreach (var actor in Allowed) Button((sender == actor.Actor ? "✓ " : "") + actor.Actor + " · " + Organization.RoleName(actor.Role), () =>
            {
                owner.CancelCommunicationVoice(); SelectSender(actor.Actor); audienceEdited = true;
                status = "Отправитель выбран. Текст сохранён; выберите разрешённый адрес."; page = Page.Addresses; Render(); panel.Layout();
            });
        }
        private void AddressChoices()
        {
            if (!SenderAllowed) { Note("Сначала выберите отправителя.", AtlasUi.Rust); return; }
            Note($"От «{sender}» · только разрешённые адреса", AtlasUi.Teal);
            foreach (var target in Addresses) Button((address == target.Address ? "✓ " : "") + target.Address + (target.Group ? " · группа" : ""), () =>
            {
                owner.CancelCommunicationVoice(); address = target.Address; previousAddresses[sender!] = address; audienceEdited = true;
                status = "Адрес выбран. Текст сохранён; отправка требует отдельного подтверждения."; page = Page.Editor; Render(); panel.Layout();
            });
            if (Addresses.Length == 0) Note("Нет известных разрешённых адресов. Выберите другого отправителя или дождитесь сведений.", AtlasUi.Rust);
        }
        private void Details()
        {
            if (TerraInput) { TerraHistory(); return; }
            Button("Выбрать участников…", () => { page = Page.Recipients; Render(); panel.Layout(); });
            foreach (string id in audience)
            {
                var actor = active.View(id); var existing = actor.Brief.Directive;
                Note(id + " · " + Organization.RoleName(actor.Brief.Role), AtlasUi.Teal, true);
                Note(existing == null ? "Действующего указания нет." : $"Текущее №{actor.Brief.DirectiveRevision}: «{existing.Text}»", AtlasUi.Ink, false, "InstructionEffect_" + id);
                Note(submitted ? "Получение программой и выполнение проверяются отдельно." : existing == null ? "Будет задано временное указание." : "Подтверждение заменит это указание целиком.", AtlasUi.Muted);
                if (actor.Brief.Role is ActorRole.Operator or ActorRole.Onboard)
                {
                    var assigned = actor.Controls.Where(c => c.Actor == id).ToArray();
                    var missing = assigned.Where(c => !actor.Permissions.Any(p => p.Allowed && p.Key == new PermissionKey(id, PermissionKind.Candidate, c.Vehicle, c.Function))).ToArray();
                    if (assigned.Length == 0) Note("Управление машиной по доступным сведениям не подтверждено.", AtlasUi.Rust);
                    else if (missing.Length > 0) Note("Допуск не подтверждён: " + string.Join(", ", missing.Select(c => FunctionProfile.Label(c.Function) + " «" + c.Vehicle + "»")), AtlasUi.Rust);
                }
                Button(bindings.GetValueOrDefault(id) is { } task ? "К задаче «" + task + "»" : "Без привязки к задаче", () => { bindingActor = id; page = Page.Binding; Render(); panel.Layout(); });
                if (!submitted && audience.Length == 1 && existing != null)
                    Button("Снять это указание…", () => { owner.CancelCommunicationVoice(); removalArmed = true; status = "Снимется только текущее указание этого участника. Подтвердите снятие нижней кнопкой."; Render(); });
            }
        }
        private void BindingChoices()
        {
            if (bindingActor == null || !audience.Contains(bindingActor)) return;
            Note("Привязка снимает указание, когда участник узнаёт о завершении или отмене задачи.", AtlasUi.Muted);
            void Choose(string? id) { owner.CancelCommunicationVoice(); bindings[bindingActor] = id; audienceEdited = true; status = "Привязка изменена. Проверьте условие снятия указания."; page = Page.Details; Render(); panel.Layout(); }
            Button("Без привязки к задаче", () => Choose(null));
            foreach (var task in active.View(bindingActor).Brief.Tasks.Where(t => t.State == TaskState.Active)) Button("К задаче «" + task.Id + "»: " + task.Text, () => Choose(task.Id));
        }
        private void Hints()
        {
            Note("Фразы встроенной программы. Нажатие добавляет фразу в конец черновика; ничего не передаётся.", AtlasUi.Muted);
            foreach (string phrase in new[] { "Жди задачи", "Без воздействия", "Действуй" }) Button("+ " + phrase, () => Append(phrase));
            Note("Точку маршрута удобно выбрать на карте. Сложные пожелания вроде «береги заряды» не заменяют поддерживаемые фразы.", AtlasUi.Muted);
        }
        private void Append(string phrase)
        {
            owner.CancelCommunicationVoice();
            string original = Field.Text.TrimEnd();
            string? combined = null;
            if (original.Length == 0) combined = phrase;
            else
            {
                var phrases = ReferenceProgram.Preview(original, active.Terrain, out var wait);
                if (phrases.Count > 0 && phrases.All(p => p.Item2 == ReferenceSyntax.Command))
                {
                    if (phrase == "Действуй" && wait != ReferenceWait.None) combined = original + "\n" + phrase;
                    else if (audience.Length == 1 && active.View(audience[0]).Assignment?.Vehicle is { } vehicle)
                        combined = ReferenceHints.Example(original, phrase, vehicle, barePrimary: true);
                }
            }
            if (combined == null)
            {
                status = "Не удалось безопасно добавить фразу к этому формату указания. Исходный текст сохранён; отредактируйте его вручную.";
                Render(); return;
            }
            SetText(combined);
            status = "Фраза добавлена к тексту. Проверьте полный черновик перед подтверждением.";
            page = Page.Editor; Render(); panel.Layout(); Field.GrabFocus();
        }
        private Label Note(string value, Color color, bool bold = false, string? name = null)
        {
            var label = BattleCommunicationPanel.Copy(value, 13, color, bold);
            if (name != null) label.Name = name;
            label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            content.AddChild(label); return label;
        }
        private void Button(string caption, Action action, string? name = null)
        {
            var button = AtlasUi.ActionButton(caption, action, AtlasAction.Secondary);
            if (name != null) button.Name = name;
            button.CustomMinimumSize = new(0, 30); button.AddThemeFontSizeOverride("font_size", 13);
            button.ClipText = true; button.TooltipText = caption;
            content.AddChild(button);
        }
        private void Submit()
        {
            if (owner.battleInputReviewActive || submitted || waiting != null) return;
            owner.CancelCommunicationVoice();
            string? invalid = ContextProblem();
            if (invalid != null) { status = invalid + " Текст сохранён; ничего не передано."; Render(); return; }
            if (!removalArmed && string.IsNullOrWhiteSpace(Field.Text)) { status = "Добавьте текст перед передачей. Пустой текст не снимает указание."; Render(); return; }
            if (mail)
            {
                if (!SenderAllowed || SelectedAddress() is not { } target) { status = "Выберите отправителя и известный разрешённый адрес."; Render(); return; }
                if (!active.CanSave) { status = "Нажмите «К моменту отправки». Письмо ещё не отправлено."; Render(); return; }
                try
                {
                    var result = active.SendPlayerMail(sender!, target.Address, Field.Text, confirm: confirmation.ButtonPressed);
                    if (!result.Accepted) { status = "Письмо не принято к передаче. Проверьте отправителя, адрес и очередь. Текст сохранён."; Render(); return; }
                    var evidence = active.SenderMailEvidence(sender!, result.Number!.Value);
                    var facts = new List<string>();
                    if (result.Partial) facts.Add("Принята только часть передачи группе");
                    if (evidence.Queued) facts.Add("В очереди отправителя");
                    if (evidence.Sending) facts.Add("Передаётся с устройства отправителя");
                    if (evidence.DeliveredLocally) facts.Add("Есть доставка на общем устройстве");
                    if (evidence.Acknowledged) facts.Add("Подтверждение получено по связи");
                    if (!evidence.DeliveredLocally && !evidence.Acknowledged) facts.Add("Доставка не подтверждена");
                    status = $"Письмо №{result.Number}: " + string.Join(". ", facts) + ". Продолжите бой и проверьте события отправителя. Исполнение не подтверждено.";
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                { status = error.Message + " Текст сохранён."; Render(); return; }
            }
            else
            {
                if (audience.Length == 0 || removalArmed && audience.Length != 1) { status = "Отметьте получателей. Снятие доступно только одному участнику."; Render(); return; }
                var results = new List<string>(); int written = 0;
                foreach (string id in audience.ToArray())
                {
                    try
                    {
                        if (TerraInput)
                        {
                            var message = active.SendPlayerMessage(id, playerKind, Field.Text,
                                playerKind == PlayerMessageKind.Instruction ? playerDuration : PlayerInstructionDuration.Once);
                            playerReceipt = message.Number;
                            playerReceiptText = PlayerReceipt(message);
                            written++; results.Add(playerReceiptText); continue;
                        }
                        active.SetDirective(id, removalArmed ? null : new(Field.Text, bindings.GetValueOrDefault(id)));
                        written++;
                        results.Add(removalArmed ? $"«{id}»: указание снято" : $"«{id}»: записано №{active.View(id).Brief.DirectiveRevision}");
                    }
                    catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                    { results.Add($"«{id}»: не записано — {error.Message}"); }
                }
                status = string.Join("\n", results) + (written == 0 ? "\nНичего не записано. Проверьте результаты." : TerraInput ? "" :
                    "\nПродолжите бой. Указание попадёт в следующее решение, если останется в силе. Ответы проверьте в событиях участников; выполнение наблюдайте отдельно.");
            }
            receipt = (ShortTarget, status, mail ? [sender!] : audience.ToArray());
            submitted = true; audienceEdited = removalArmed = false; fixedAudience = null; draftProblem = null;
            page = Page.Editor; baseline = Field.Text;
            owner.Refresh(); Render(); scroll.ScrollVertical = 0; panel.Layout();
        }

        public void CancelBoundary(string? message = null)
        {
            if (owner.updateMailBoundary != CheckBoundary) return;
            owner.updateMailBoundary = null; waiting = null;
            if (active == owner.episode) active.Paused = true;
            if (message != null) status = message;
        }
        private void ReachBoundary()
        {
            owner.CancelCommunicationVoice();
            if (waiting != null)
            {
                CancelBoundary(); status = "Бой остановлен. Текст и адрес сохранены; письмо не отправлено.";
                owner.RefreshControls(); Render(); return;
            }
            if (!mail || submitted || active != owner.episode || active.Finished || active.TechnicallyStopped ||
                !SenderAllowed || SelectedAddress() is not { } target) return;
            if (owner.NeedsProgram || active.Cycle.TechnicalPause && active.Cycle.Status.Any(s => !s.Ready))
            { status = "Сначала восстановите программы в «Сеансе». Текст сохранён; письмо не отправлено."; Render(); return; }
            if (active.CanSave) { Render(); return; }
            previousAddresses[sender!] = target.Address;
            waiting = (sender!, target.Address, Field.Text, confirmation.ButtonPressed);
            owner.updateMailBoundary = CheckBoundary;
            active.Paused = false;
            owner.RefreshControls(); CheckBoundary(); Render();
        }
        private void CheckBoundary()
        {
            if (waiting is not { } frozen) return;
            string? interruption = active != owner.episode ? "Сеанс изменился." : active.Finished ? "Бой завершился до отправки."
                : active.TechnicallyStopped ? "Бой прерван." : owner.NeedsProgram ? "Нужно подключить программу участника."
                : active.Cycle.TechnicalPause && active.Cycle.Status.Any(s => !s.Ready) ? "Техническая пауза: проверьте программы в «Сеансе»."
                : active.Paused ? "Бой остановлен." : !SenderAllowed || sender != frozen.Sender || address != frozen.Address || Field.Text != frozen.Text || confirmation.ButtonPressed != frozen.Confirm
                    ? "Контекст письма изменился; бой остановлен." : null;
            if (interruption != null)
            {
                CancelBoundary(); status = interruption + " Текст сохранён; письмо не отправлено.";
                owner.RefreshControls(); Render(); return;
            }
            if (!active.CanSave)
            { status = "Бой идёт · ждём конца текущего цикла. Письмо не отправлено."; Render(); return; }
            bool changed = senderSnapshot == null || !SameContext(senderSnapshot, active.View(frozen.Sender));
            CancelBoundary(); SelectSender(frozen.Sender);
            status = SelectedAddress() == null ? $"Адрес «{frozen.Address}» больше недоступен. Выберите адрес явно; письмо не отправлено." :
                (changed ? "Вводные или полномочия отправителя изменились. " : "Бой на паузе. ") +
                $"Проверьте отправителя «{sender}», адрес «{address}» и текст. Нажмите «Отправить письмо»; пока ничего не отправлено.";
            owner.Refresh(); Render(); panel.Layout();
        }
    }
}
