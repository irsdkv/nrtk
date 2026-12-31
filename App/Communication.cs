using Godot;

namespace Nrtk;

public partial class Battle
{
    private enum BattleInputMode { Directive, Mail, Interface }
    private BattleCommunicationPanel? battleCommunication;
    private bool battleInputReviewActive;
    private Action? updateMailBoundary;
    private bool BattleInterfaceInputActive => battleCommunication?.Mode == BattleInputMode.Interface;
    private bool BattleInputBusy => battleInputReviewActive || battleCommunication?.Busy == true;

    private void SetupBattleCommunication()
    {
        if (GodotObject.IsInstanceValid(battleCommunication)) return;
        battleCommunication = new BattleCommunicationPanel(this);
        battleInputHost.AddChild(battleCommunication);
        battleCommunication.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        battleInputHost.Resized += battleCommunication.Layout;
        battleCommunication.Mount();
    }

    private void RefreshBattleCommunication()
    {
        if (!GodotObject.IsInstanceValid(battleCommunication)) return;
        battleCommunication!.Refresh();
    }

    private void SetBattleInputMode(BattleInputMode mode, bool expand = true)
    {
        SetupBattleCommunication();
        battleCommunication!.Select(mode, expand);
    }

    private bool ShowCommunication(bool mail = false, string? draft = null, string? recipient = null,
        Func<string?>? draftProblem = null, string[]? initialAudience = null, string? initialMailAddress = null)
    {
        if (episode == null) return false;
        SetupBattleCommunication();
        return battleCommunication!.Open(mail, draft, recipient, draftProblem, initialAudience, initialMailAddress);
    }

    private sealed partial class BattleCommunicationPanel : Control
    {
        private readonly Battle owner;
        private readonly Button destination;
        private readonly Label compact;
        private readonly HBoxContainer modes;
        private readonly CommunicationPane directives, mail;
        private readonly TextEdit commands;
        private readonly Control commandBody;
        private readonly Button commandSubmit;
        private BattleInputMode mode;
        private Episode mountedEpisode;
        private string handoffProblem = "";

        public BattleCommunicationPanel(Battle owner)
        {
            this.owner = owner;
            mountedEpisode = owner.episode;
            Name = "BattleCommunication";
            MouseFilter = MouseFilterEnum.Ignore;
            destination = AtlasUi.ActionButton("", ChooseDestination, AtlasAction.Selected);
            AtlasUi.Paint(destination, AtlasAction.Selected, 4);
            destination.Name = "BattleInputDestination";
            destination.ClipText = true;
            destination.Alignment = HorizontalAlignment.Left;
            destination.AddThemeFontSizeOverride("font_size", 13);
            AddChild(destination);
            compact = Copy("", 12, AtlasUi.Muted);
            compact.Name = "BattleInputStatus";
            compact.ClipText = true;
            AddChild(compact);
            modes = new HBoxContainer { Name = "BattleInputModes" };
            modes.AddThemeConstantOverride("separation", 4);
            AddChild(modes);
            foreach (var (value, caption) in new[] { (BattleInputMode.Directive, "Указание"), (BattleInputMode.Mail, "Почта"), (BattleInputMode.Interface, "Интерфейс") })
            {
                var button = AtlasUi.ActionButton(caption, () => owner.SetBattleInputMode(value), AtlasAction.Secondary);
                button.Name = "InputMode_" + value;
                button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                button.AddThemeFontSizeOverride("font_size", 13);
                modes.AddChild(button);
            }
            directives = new(owner, this, false);
            mail = new(owner, this, true);
            commands = CreateField("VoiceControlText");
            commandBody = new Control { Name = "InterfaceInputBody" };
            commandSubmit = AtlasUi.ActionButton("Открыть / выбрать", () => { }, AtlasAction.Primary);
            commandSubmit.Name = "InterfaceInputSubmit";
            AddChild(commands); AddChild(commandBody); AddChild(commandSubmit);
            commands.FocusEntered += Editing;
            BindTextSubmit(commands, commandSubmit, () => mode == BattleInputMode.Interface &&
                !owner.battleInputReviewActive && owner.BattleInterfaceInputCurrent());
            TreeExiting += owner.CancelCommunicationVoice;
        }

        public BattleInputMode Mode => mode;
        public bool Busy => directives.Busy || mail.Busy || !string.IsNullOrWhiteSpace(commands.Text);
        private CommunicationPane Pane => mode == BattleInputMode.Mail ? mail : directives;
        private TextEdit Field => mode == BattleInputMode.Interface ? commands : Pane.Field;

        public void Mount()
        {
            owner.SetupBattleInterfaceInput(commands, commandBody, commandSubmit);
            mode = owner.view == null ? BattleInputMode.Interface : BattleInputMode.Directive;
            directives.Initialize(); mail.Initialize();
            BindVoice(); Refresh();
        }

        public bool Open(bool isMail, string? draft, string? recipient, Func<string?>? draftProblem,
            string[]? initialAudience, string? initialMailAddress)
        {
            var target = isMail ? mail : directives;
            bool accepted = target.Open(draft, recipient, draftProblem, initialAudience, initialMailAddress);
            if (!accepted)
            {
                handoffProblem = "Черновик сохранён. Проверьте ввод.";
                owner.SetBattleInputExpanded(true); Layout();
                return false;
            }
            handoffProblem = "";
            Select(isMail ? BattleInputMode.Mail : BattleInputMode.Directive, true);
            return true;
        }

        public void Select(BattleInputMode next, bool expand)
        {
            handoffProblem = "";
            if (next != mode)
            {
                owner.CancelCommunicationVoice();
                Pane.CancelBoundary("Режим изменён; письмо не отправлено.");
                mode = next;
                BindVoice();
            }
            if (expand)
            {
                Editing();
                if (mode != BattleInputMode.Interface) Pane.ShowEditor();
                Field.GrabFocus();
            }
            Refresh();
        }

        private void Editing()
        {
            if (owner.episode != null) owner.episode.Paused = true;
            owner.SetBattleInputExpanded(true);
            owner.RefreshControls();
            Layout();
        }

        private void ChooseDestination()
        {
            Editing();
            if (owner.battleInputReviewActive) return;
            if (mode == BattleInputMode.Interface) commands.GrabFocus();
            else Pane.ChooseAudience();
            Layout();
        }

        private void BindVoice()
        {
            var boundMode = mode;
            var boundPane = Pane;
            owner.AttachBattleInputVoice(Field,
                () => mode == boundMode && (boundMode == BattleInputMode.Interface ? owner.BattleInterfaceInputCurrent() : boundPane.CurrentForVoice),
                () => boundMode == BattleInputMode.Interface ? owner.BattleInterfaceInputTarget() : boundPane.Target,
                value => boundMode == BattleInputMode.Interface || boundPane.SupportsReference ? RussianVoice.SuggestCommand(value) : null,
                () => { Editing(); if (boundMode != BattleInputMode.Interface && boundPane.PrepareForVoice()) boundPane.ShowEditor(); },
                active => { if (mode == boundMode) { owner.battleInputReviewActive = active; Layout(); } },
                () => mode == boundMode && boundMode != BattleInputMode.Interface && boundPane.CanPrepareNext);
        }

        public void Refresh()
        {
            if (owner.episode != mountedEpisode)
            {
                owner.CancelCommunicationVoice();
                directives.CancelBoundary("Сеанс сменился.");
                mail.CancelBoundary("Сеанс сменился.");
                mountedEpisode = owner.episode;
                directives.Initialize(); mail.Initialize(); commands.Text = ""; commands.ClearUndoHistory();
                mode = owner.view == null ? BattleInputMode.Interface : BattleInputMode.Directive;
                BindVoice();
            }
            directives.Refresh(); mail.Refresh();
            owner.RefreshBattleInterfaceInput();
            Layout();
        }

        public void Layout()
        {
            if (!IsInsideTree()) return;
            float width = owner.battleInputHost.Size.X;
            bool expanded = owner.battleInputExpanded && !owner.battleSidebarFolded;
            bool recording = owner.battleInputReviewActive;
            bool voiceStatus = owner.battleVoiceReviewHost.GetChildren().OfType<Control>().Any(child => child.Visible);
            destination.Position = new(92, 4); destination.Size = new(Math.Max(200, width - 100), 26);
            destination.Text = mode == BattleInputMode.Interface ? "Интерфейс · открыть команды" : Pane.ActionCaption;
            destination.TooltipText = (mode == BattleInputMode.Interface ? "Открыть команды интерфейса\n" + owner.BattleInterfaceInputTarget() : "Сменить получателя или отправителя и адрес\n" + Pane.Target);
            destination.Disabled = recording;
            compact.Position = new(92, 35); compact.Size = new(Math.Max(200, width - 100), 18);
            compact.Text = handoffProblem.Length > 0 ? handoffProblem : recording ? "Голосовой ввод" :
                mode == BattleInputMode.Interface ? "Сведения: " + (owner.interfaceActor ?? "Исследователь") +
                    (owner.interfaceVehicle == null ? "" : " · " + owner.interfaceVehicle) : Pane.ObservationCaption;
            compact.TooltipText = mode == BattleInputMode.Interface && handoffProblem.Length == 0 && !recording ? owner.BattleInterfaceInputTarget() : compact.Text;
            compact.AddThemeColorOverride("font_color", handoffProblem.Length > 0 ? AtlasUi.Rust : AtlasUi.Ink);
            compact.Visible = (expanded || recording) && compact.Text.Length > 0;
            modes.Position = new(8, 56); modes.Size = new(width - 16, 28); modes.Visible = expanded;
            foreach (var button in modes.GetChildren().OfType<Button>())
            {
                if (button.Name == "InputMode_Directive")
                    button.Text = owner.episode.Scenario.Actors.Any(a => TerraGame.IsTerra(a.Program)) ? "Командир" : "Указание";
                AtlasUi.Paint(button, button.Name == "InputMode_" + mode ? AtlasAction.Selected : AtlasAction.Secondary, 4);
            }
            foreach (var (pane, value) in new[] { (directives, BattleInputMode.Directive), (mail, BattleInputMode.Mail) })
                pane.Layout(width, expanded, mode == value, voiceStatus);
            bool command = mode == BattleInputMode.Interface;
            commands.Visible = command;
            commands.Position = expanded ? new(8, 88) : new(92, 34);
            commands.Size = expanded ? new(width - 16, ExpandedFieldHeight(commands)) : new(Math.Max(200, width - 100), 30);
            FitField(commands, expanded);
            commandBody.Visible = command && expanded && !voiceStatus;
            commandBody.Position = new(8, 92 + ExpandedFieldHeight(commands)); commandBody.Size = new(width - 16, 166 - ExpandedFieldHeight(commands));
            commandSubmit.Visible = command && expanded;
            commandSubmit.Position = new(8, 262); commandSubmit.Size = new(width - 16, 32);
            owner.battleVoiceReviewHost.Position = new(8, 92 + ExpandedFieldHeight(Field));
            owner.battleVoiceReviewHost.Size = new(width - 16, 166 - ExpandedFieldHeight(Field));
            owner.battleVoiceReviewHost.Visible = voiceStatus && expanded;
        }

        public static Label Copy(string text, int size, Color color, bool bold = false)
        {
            var label = AtlasUi.Text(text, size, color, bold);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            return label;
        }
        public static float ExpandedFieldHeight(TextEdit field) =>
            Math.Max(80, field.GetLineHeight() * 3 + 12);

        public static void FitField(TextEdit field, bool expanded)
        {
            var paper = (StyleBoxFlat)field.GetThemeStylebox("normal");
            float padding = expanded ? 6 : 2;
            if (paper.ContentMarginTop == padding) return;
            paper.ContentMarginTop = paper.ContentMarginBottom = padding;
        }
        public static TextEdit CreateField(string name)
        {
            var field = new TextEdit { Name = name, WrapMode = TextEdit.LineWrappingMode.Boundary };
            var paper = new StyleBoxFlat { BgColor = AtlasUi.White, BorderColor = AtlasUi.Edge };
            paper.SetBorderWidthAll(1); paper.SetContentMarginAll(6); paper.SetCornerRadiusAll(4);
            field.AddThemeStyleboxOverride("normal", paper);
            field.AddThemeStyleboxOverride("read_only", paper);
            field.AddThemeFontOverride("font", AtlasUi.Body);
            field.AddThemeFontSizeOverride("font_size", 15);
            field.AddThemeColorOverride("font_color", AtlasUi.Ink);
            field.AddThemeColorOverride("font_placeholder_color", AtlasUi.Muted);
            field.AddThemeColorOverride("font_readonly_color", AtlasUi.Ink);
            field.AddThemeColorOverride("caret_color", AtlasUi.Teal);
            StyleTextSelection(field);
            return field;
        }
    }
}
