using Godot;

namespace Nrtk;

// A visible form owns one microphone. Selecting a field captures its actual context.
internal partial class FieldVoiceRow : VBoxContainer
{
    private readonly Label caption = AtlasUi.Text("Выберите поле для диктовки", 13, AtlasUi.Ink, true);
    private readonly Label example = AtlasUi.Text("Мышью или Tab; затем нажмите «Голос».", 11, AtlasUi.Muted);
    private readonly HBoxContainer actions = new();
    private readonly Control statusHost;
    private readonly bool compact;
    private Control? selected;
    private Action? cancel, selectAgain;
    internal Action<bool>? ReviewActive { get; init; }
    internal Action<Control>? RevealField { get; init; }
    internal Action<bool>? StatusVisible { get; init; }
    internal event Action? ActivityChanged;
    internal bool Busy => actions.GetChildren().OfType<VoiceInput>().Any(input => input.Busy);

    public FieldVoiceRow() : this(null) { }

    public FieldVoiceRow(Control? externalStatus)
    {
        compact = externalStatus != null;
        statusHost = externalStatus ?? new VBoxContainer { Name = "NumericVoiceReview" };
        AddThemeConstantOverride("separation", 2);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        caption.Name = "NumericVoiceTarget";
        caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        caption.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        caption.MaxLinesVisible = 2;
        caption.MouseFilter = MouseFilterEnum.Pass;
        caption.Visible = !compact;
        row.AddChild(caption);
        actions.Name = "NumericVoiceActions";
        row.AddChild(actions);
        AddChild(row);
        example.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        example.MaxLinesVisible = 1;
        example.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        example.MouseFilter = MouseFilterEnum.Pass;
        example.Visible = !compact;
        AddChild(example);
        if (!compact) AddChild(statusHost);
        Reset();
    }

    internal void Reset() { ClearSelection(); Hide(); }

    internal void CancelDictation() => cancel?.Invoke();

    internal void ClearSelection()
    {
        cancel?.Invoke();
        cancel = null;
        selected = null;
        selectAgain = null;
        foreach (var child in actions.GetChildren()) { actions.RemoveChild(child); child.QueueFree(); }
        var inactive = AtlasUi.ActionButton("Голос", () => { }, AtlasAction.Secondary);
        inactive.Disabled = true;
        inactive.TooltipText = "Сначала выберите поле мышью или клавишей Tab.";
        actions.AddChild(inactive);
        caption.Text = "Выберите поле для диктовки";
        caption.TooltipText = "";
        example.Text = "Мышью или Tab; затем нажмите «Голос».";
        example.TooltipText = example.Text;
        if (compact) statusHost.Hide();
        StatusVisible?.Invoke(false);
    }

    internal void Register(LineEdit field, string label, Func<bool> current, string target, NumericVoiceKind kind)
    {
        Func<string, string?> normalize = kind switch
        {
            NumericVoiceKind.Seconds => RussianVoice.SuggestSeconds,
            NumericVoiceKind.Clock => RussianVoice.SuggestClock,
            _ => RussianVoice.SuggestNumber
        };
        string hint = kind switch
        {
            NumericVoiceKind.Seconds => "«десять минут» → 600 с; затем «Применить».",
            NumericVoiceKind.Clock => "«восемь часов тридцать минут» → 08:30:00.",
            _ => "«сорок пять» → 45; «ноль запятая пять» → 0.5."
        };
        Register(field, label, () => (current, target), normalize, true, hint);
    }

    internal void Register(Control field, string label, Func<(Func<bool> Current, string Target)> bind,
        Func<string, string?>? normalize = null, bool replaceValue = false,
        string hint = "«Стоп» вставит речь в поле. Проверьте текст и подтвердите обычной кнопкой.")
    {
        if (field is not TextEdit and not LineEdit) throw new ArgumentException("Нужно текстовое поле.", nameof(field));
        Show();
        if (field.AccessibilityName.Length == 0) field.AccessibilityName = label;
        field.FocusEntered += Select;
        field.TreeExiting += () =>
        {
            if (GodotObject.IsInstanceValid(this) && IsInsideTree() && selected == field) ClearSelection();
        };

        void Select()
        {
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() || selected == field) return;
            ClearSelection();
            var context = bind();
            bool Current() => field.IsVisibleInTree() && context.Current();
            if (!Current()) return;
            Show();
            foreach (var child in actions.GetChildren()) { actions.RemoveChild(child); child.QueueFree(); }
            selected = field;
            selectAgain = Select;
            caption.Text = label;
            caption.TooltipText = context.Target;
            example.Text = example.TooltipText = hint;
            Control statusRoot = null!;
            void Status()
            {
                bool visible = GodotObject.IsInstanceValid(statusRoot) && statusRoot.Visible;
                if (compact) statusHost.Visible = visible;
                StatusVisible?.Invoke(visible);
            }
            void Active(bool active)
            {
                if (compact && active) statusHost.Show();
                Status();
                example.Visible = !compact && !active;
                ReviewActive?.Invoke(active);
                ActivityChanged?.Invoke();
                if (active) Callable.From(() => { if (Current()) RevealField?.Invoke(field); }).CallDeferred();
            }
            cancel = field is TextEdit paragraph
                ? VoiceInput.Attach(actions, statusHost, paragraph, Current, () => context.Target, normalize, activeChanged: Active, compactStatus: compact)
                : VoiceInput.Attach(actions, statusHost, (LineEdit)field, Current, () => context.Target, normalize,
                    activeChanged: Active, replaceValue: replaceValue, compactStatus: compact);
            statusRoot = statusHost.GetNode<Control>("VoiceStatusRoot");
            statusRoot.VisibilityChanged += Status;
            Status();
            ((Button)actions.FindChild("VoiceOpen", true, false)).AccessibilityName = $"Диктовка · {context.Target}";
        }
    }

    internal void RefreshSelection()
    {
        var select = selectAgain;
        ClearSelection();
        select?.Invoke();
    }

    internal static bool BindFileName(FileDialog dialog, Func<bool> current, string target,
        Action<string>? selected = null, Action? refused = null)
    {
        if (dialog.UseNativeDialog || dialog.GetOkButton().GetParent() is not Container actions)
        {
            if (selected != null) dialog.FileSelected += file => selected(file);
            return false;
        }
        var status = new VBoxContainer { Visible = false };
        dialog.GetVBox().AddChild(status);
        var voice = new FieldVoiceRow(status);
        actions.AddChild(voice);
        var field = dialog.GetLineEdit();
        voice.Register(field, "Имя файла", () => (() => dialog.Visible && current(), target));
        bool hiddenWhileBusy = false;
        dialog.VisibilityChanged += () => hiddenWhileBusy = !dialog.Visible && voice.Busy;
        field.GuiInput += input =>
        {
            if (voice.Busy && input is InputEventKey { Keycode: Key.Enter or Key.KpEnter }) field.AcceptEvent();
        };
        var ok = dialog.GetOkButton();
        ok.GuiInput += input =>
        {
            if (voice.Busy && (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } ||
                input is InputEventKey { Keycode: Key.Enter or Key.KpEnter or Key.Space })) ok.AcceptEvent();
        };
        dialog.FileSelected += file =>
        {
            if (voice.Busy || hiddenWhileBusy)
            {
                voice.CancelDictation();
                refused?.Invoke();
                dialog.QueueFree();
                return;
            }
            selected?.Invoke(file);
        };
        return true;
    }

    public override void _Ready() => GetViewport().GuiFocusChanged += FocusChanged;

    private void FocusChanged(Control field)
    {
        if (selected != null && field is TextEdit or LineEdit && field != selected) ClearSelection();
    }

    public override void _ExitTree()
    {
        GetViewport().GuiFocusChanged -= FocusChanged;
        cancel?.Invoke(); cancel = null; selected = null;
    }
}
