using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private bool FieldsReady()
    {
        if (pendingFields) Alert(submit.Visible
            ? "Сначала нажмите «Применить» или «Сбросить поля». Введённые значения остались в форме."
            : "Подтвердите назначение программы или нажмите «Сбросить выбор».", true);
        return !pendingFields;
    }

    private Button Removal(string caption, Action remove)
    {
        var button = Act(caption, remove);
        button.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        A.Paint(button, AtlasAction.Danger, 12);
        return button;
    }

    private void MarkFields()
    {
        pendingFields = true;
        Alert("Чтобы изменить сценарий, нажмите «Применить». Чтобы отменить ввод — «Сбросить поля».");
    }

    private OptionButton Navigate(string name, IEnumerable<string> labels, int index, Action<int> navigate)
    {
        var select = Choice(labels);
        select.Name = name;
        select.Select(index);
        select.TooltipText = select.Text;
        select.ItemSelected += i =>
        {
            if (!FieldsReady()) { select.Select(index); return; }
            navigate((int)i);
            RefreshPlan();
            planEditor.FindChild(name, true, false)?.CallDeferred(Control.MethodName.GrabFocus);
        };
        return select;
    }

    private T Labeled<T>(string label, T control) where T : Control
    {
        var row = Row();
        var caption = A.Text(label, 15, A.Ink, true);
        caption.CustomMinimumSize = new(245, 32);
        caption.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        control.AccessibilityName = label;
        row.AddChild(caption);
        control.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(control);
        return control;
    }

    private LineEdit Entry(string label, string value, NumericVoiceKind? numeric = null)
    {
        var input = Labeled(label, Field(value));
        input.TextChanged += _ => MarkFields();
        if (numeric is { } kind) RegisterPlanNumber(input, label, kind);
        else RegisterPlanText(input, label);
        return input;
    }

    private LineEdit NumericEntry(string label, string value, NumericVoiceKind kind = NumericVoiceKind.Number)
    {
        return Entry(label, value, kind);
    }

    private OptionButton SelectField(string label, IEnumerable<string> choices, int index)
    {
        var select = Labeled(label, Choice(choices));
        select.Select(index);
        select.MouseEntered += () => select.TooltipText = select.Text;
        select.ItemSelected += _ => MarkFields();
        return select;
    }

    private TextEdit Paragraph(string label, string value, int height = 82,
        Func<string, string?>? normalize = null, Func<string>? detail = null)
    {
        form.AddChild(Text(label, 15, Ink, true));
        var edit = new TextEdit
        {
            Text = value, CustomMinimumSize = new(0, height),
            WrapMode = TextEdit.LineWrappingMode.Boundary
        };
        var frame = Box(A.White);
        frame.SetBorderWidthAll(1);
        frame.BorderColor = A.Edge;
        edit.AccessibilityName = label;
        edit.AddThemeStyleboxOverride("normal", frame);
        edit.AddThemeColorOverride("font_color", Ink);
        edit.AddThemeColorOverride("caret_color", Teal);
        edit.AddThemeColorOverride("selection_color", Mint);
        edit.AddThemeColorOverride("font_selected_color", Ink);
        edit.AddThemeFontSizeOverride("font_size", 16);
        edit.TextChanged += MarkFields;
        RegisterPlanText(edit, label, normalize, detail);
        form.AddChild(edit);
        return edit;
    }

    private Func<Point?> Coordinates(Point? point)
    {
        var row = Row();
        var label = Text("Точка · X и Y, м", 15, Ink, true);
        label.CustomMinimumSize = new(245, 32);
        row.AddChild(label);
        var x = Field(point?.X.ToString() ?? "");
        var y = Field(point?.Y.ToString() ?? "");
        foreach (var field in new[] { x, y })
        {
            field.PlaceholderText = field == x ? "X" : "Y";
            field.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            field.TextChanged += _ => MarkFields();
            row.AddChild(field);
            RegisterPlanNumber(field, field == x ? "Точка · X, м" : "Точка · Y, м");
        }
        return () => ReadPoint(x, y);
    }

    private static Point? ReadPoint(LineEdit x, LineEdit y) =>
        x.Text.Trim() == "" && y.Text.Trim() == "" ? null :
            new(Parse<double>(x.Text, "X"), Parse<double>(y.Text, "Y"));
}
