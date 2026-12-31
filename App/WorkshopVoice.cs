using Godot;

namespace Nrtk;

internal enum NumericVoiceKind { Number, Seconds, Clock }

// One row belongs to the visible form; a focus change binds a fresh inert provider to the exact field.
internal partial class NumericVoiceRow : VBoxContainer
{
    private readonly Label caption = AtlasUi.Text("Выберите числовое поле", 13, AtlasUi.Ink, true);
    private readonly Label example = AtlasUi.Text("Мышью или Tab; обычный ввод с клавиатуры доступен.", 11, AtlasUi.Muted);
    private readonly HBoxContainer actions = new();
    private readonly VBoxContainer review = new() { Name = "NumericVoiceReview" };
    private LineEdit? selected;
    private Action? cancel;
    internal Action<bool>? ReviewActive { get; init; }

    public NumericVoiceRow()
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
        AddChild(review);
        Reset();
    }

    internal void Reset()
    {
        ClearSelection();
        Hide();
    }

    internal void ClearSelection()
    {
        cancel?.Invoke();
        cancel = null;
        selected = null;
        foreach (var child in actions.GetChildren()) { actions.RemoveChild(child); child.QueueFree(); }
        var inactive = AtlasUi.ActionButton("Голос", () => { }, AtlasAction.Secondary);
        inactive.Disabled = true;
        inactive.TooltipText = "Сначала выберите числовое поле мышью или клавишей Tab.";
        actions.AddChild(inactive);
        caption.Text = "Выберите числовое поле";
        caption.TooltipText = "";
        example.Text = "Мышью или Tab; обычный ввод с клавиатуры доступен.";
        example.TooltipText = example.Text;
    }

    internal void Register(LineEdit field, string label, Func<bool> current, string target, NumericVoiceKind kind)
    {
        Show();
        if (field.AccessibilityName.Length == 0) field.AccessibilityName = label;
        field.FocusEntered += Select;
        field.TreeExiting += () =>
        {
            if (GodotObject.IsInstanceValid(this) && IsInsideTree() && selected == field) ClearSelection();
        };

        void Select()
        {
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) return;
            if (selected == field) return;
            ClearSelection();
            if (!current()) return;
            foreach (var child in actions.GetChildren()) { actions.RemoveChild(child); child.QueueFree(); }
            selected = field;
            caption.Text = label;
            caption.TooltipText = target;
            example.Text = kind switch
            {
                NumericVoiceKind.Seconds => "«десять минут» → 600 с; затем «Применить».",
                NumericVoiceKind.Clock => "«восемь часов тридцать минут» → 08:30:00.",
                _ => "«сорок пять» → 45; «ноль запятая пять» → 0.5."
            };
            example.TooltipText = example.Text;
            Func<string, string?> suggest = kind switch
            {
                NumericVoiceKind.Seconds => RussianVoice.SuggestSeconds,
                NumericVoiceKind.Clock => RussianVoice.SuggestClock,
                _ => RussianVoice.SuggestNumber
            };
            cancel = VoiceInput.Attach(actions, review, field, current, () => target, suggest,
                activeChanged: active =>
                {
                    example.Visible = !active;
                    ReviewActive?.Invoke(active);
                }, replaceValue: true);
        }
    }

    public override void _ExitTree() { cancel?.Invoke(); cancel = null; selected = null; }
}

public partial class Workshop
{
    private NumericVoiceRow planNumberVoice = null!, propertyNumberVoice = null!;

    private void RegisterPlanNumber(LineEdit field, string label, NumericVoiceKind kind = NumericVoiceKind.Number)
    {
        var source = scenario;
        string context = $"{label} · сторона «{TeamPresentation.Name(Side)}»" +
            (tab == 0 || string.IsNullOrEmpty(person) ? "" : $" · участник «{person}»");
        planNumberVoice.Register(field, label, () => ReferenceEquals(source, scenario), context, kind);
    }

    private void RegisterPropertyNumber(LineEdit field, string label, NumericVoiceKind kind = NumericVoiceKind.Number)
    {
        var source = draft;
        string context = $"{label} · сборка «{draft.Id}» · {SettingsSubject()}";
        propertyNumberVoice.Register(field, label, () => ReferenceEquals(source, draft), context, kind);
    }
}
