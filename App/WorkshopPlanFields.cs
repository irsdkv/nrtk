using Godot;

namespace Nrtk;

public partial class Workshop
{
    private bool FieldsReady()
    {
        if (pendingFields) Alert("Сначала примените изменения в полях или сбросьте их.", true);
        return !pendingFields;
    }

    private void MarkFields()
    {
        pendingFields = true;
        Alert("Правки в полях ещё не применены.");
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
        };
        return select;
    }

    private T Labeled<T>(string label, T control) where T : Control
    {
        var row = Row();
        var caption = Text(label, 15, Ink, true);
        caption.CustomMinimumSize = new(245, 32);
        caption.ClipText = true;
        caption.TooltipText = label;
        row.AddChild(caption);
        control.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(control);
        return control;
    }

    private LineEdit Entry(string label, string value)
    {
        var input = Labeled(label, Field(value));
        input.TextChanged += _ => MarkFields();
        return input;
    }

    private OptionButton SelectField(string label, IEnumerable<string> choices, int index)
    {
        var select = Labeled(label, Choice(choices));
        select.Select(index);
        select.ItemSelected += _ => MarkFields();
        return select;
    }

    private TextEdit Paragraph(string label, string value, int height = 82)
    {
        form.AddChild(Text(label, 15, Ink, true));
        var edit = new TextEdit
        {
            Text = value, CustomMinimumSize = new(0, height),
            WrapMode = TextEdit.LineWrappingMode.Boundary
        };
        edit.AddThemeStyleboxOverride("normal", Box(Colors.White));
        edit.AddThemeColorOverride("font_color", Ink);
        edit.AddThemeColorOverride("caret_color", Teal);
        edit.AddThemeColorOverride("selection_color", Mint);
        edit.AddThemeColorOverride("font_selected_color", Ink);
        edit.AddThemeFontSizeOverride("font_size", 16);
        edit.TextChanged += MarkFields;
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
        }
        return () => ReadPoint(x, y);
    }

    private static Point? ReadPoint(LineEdit x, LineEdit y) =>
        x.Text.Trim() == "" && y.Text.Trim() == "" ? null :
            new(Parse<double>(x.Text, "X"), Parse<double>(y.Text, "Y"));
}
