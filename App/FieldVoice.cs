using Godot;

namespace Nrtk;

// A visible form owns one microphone. Selecting a field captures its actual context.
internal partial class FieldVoiceRow : VBoxContainer
{
    private readonly Label caption = AtlasUi.Text("Выберите поле для диктовки", 13, AtlasUi.Ink, true);
    private readonly Label example = AtlasUi.Text("Мышью или Tab; затем нажмите «Голос».", 11, AtlasUi.Muted);
    private readonly HBoxContainer actions = new();
    private readonly VBoxContainer statusHost = new() { Name = "NumericVoiceReview" };
    private Control? selected;
    private Action? cancel, selectAgain;
    internal Action<bool>? ReviewActive { get; init; }
    internal Action<Control>? RevealField { get; init; }

    public FieldVoiceRow()
    {
        AddThemeConstantOverride("separation", 2);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        caption.Name = "NumericVoiceTarget";
        caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        caption.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        caption.MaxLinesVisible = 2;
        caption.MouseFilter = MouseFilterEnum.Pass;
        row.AddChild(caption);
        actions.Name = "NumericVoiceActions";
        row.AddChild(actions);
        AddChild(row);
        example.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        example.MaxLinesVisible = 1;
        example.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        example.MouseFilter = MouseFilterEnum.Pass;
        AddChild(example);
        AddChild(statusHost);
        Reset();
    }

    internal void Reset() { ClearSelection(); Hide(); }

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
            void Active(bool active)
            {
                example.Visible = !active;
                ReviewActive?.Invoke(active);
                if (active) Callable.From(() => { if (Current()) RevealField?.Invoke(field); }).CallDeferred();
            }
            cancel = field is TextEdit paragraph
                ? VoiceInput.Attach(actions, statusHost, paragraph, Current, () => context.Target, normalize, activeChanged: Active)
                : VoiceInput.Attach(actions, statusHost, (LineEdit)field, Current, () => context.Target, normalize,
                    activeChanged: Active, replaceValue: replaceValue);
        }
    }

    internal void RefreshSelection()
    {
        var select = selectAgain;
        ClearSelection();
        select?.Invoke();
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
