using Godot;

namespace Nrtk;

/// <summary>Deliberate dictation edits the actual field; its ordinary confirmation still applies.</summary>
public partial class VoiceInput : HBoxContainer
{
    private static VoiceInput? active;
    private const string DictationHint = "Начать диктовку в это поле. «Стоп» вставит текст; отправка — отдельно.";
    private Control field = null!;
    private TextEdit? paragraph;
    private LineEdit? scalar;
    private Func<bool> current = null!;
    private Func<string> target = null!;
    private Func<bool>? canPrepare;
    private Func<string, string?>? normalize;
    private Button microphone = null!;
    private VoiceDraft? draft;
    private bool replaceValue, wasDeselectOnFocusLoss, notifyingActive;
    private int[] carets = [];
    internal bool Busy => notifyingActive;

    private Action Bind(Control actions, Control field, Func<bool> current, Func<string> target,
        Func<string, string?>? normalize)
    {
        this.field = field;
        this.current = current;
        this.target = target;
        this.normalize = normalize;
        Name = "VoiceInput";
        microphone = AtlasUi.ActionButton("Голос", ToggleInline, AtlasAction.Secondary);
        microphone.Name = "VoiceOpen";
        microphone.TooltipText = DictationHint;
        microphone.AccessibilityName = "Голосовой ввод в выбранное поле";
        microphone.CustomMinimumSize = new(72, 36);
        AddChild(microphone);
        actions.AddChild(this);
        BuildInline();
        field.TreeExiting += Cancel;
        return Cancel;
    }

    private string FieldText => paragraph?.Text ?? scalar!.Text;
    private bool Attached => GodotObject.IsInstanceValid(this.field) && this.field.IsInsideTree() && IsVisibleInTree();
    private bool Current() => Attached && (paragraph?.Editable ?? scalar!.Editable) && current();
    private bool CanOpen => Current() || draft == null && Attached && canPrepare?.Invoke() == true;
    private void ScalarEdited(string text) => Cancel();

    private int[] Selection()
    {
        if (paragraph != null)
            return Enumerable.Range(0, paragraph.GetCaretCount()).SelectMany(i => new[]
            {
                paragraph.GetCaretLine(i), paragraph.GetCaretColumn(i), paragraph.HasSelection(i) ? 1 : 0,
                paragraph.HasSelection(i) ? paragraph.GetSelectionFromLine(i) : -1,
                paragraph.HasSelection(i) ? paragraph.GetSelectionFromColumn(i) : -1,
                paragraph.HasSelection(i) ? paragraph.GetSelectionToLine(i) : -1,
                paragraph.HasSelection(i) ? paragraph.GetSelectionToColumn(i) : -1,
                paragraph.HasSelection(i) ? paragraph.GetSelectionOriginLine(i) : -1,
                paragraph.HasSelection(i) ? paragraph.GetSelectionOriginColumn(i) : -1
            }).ToArray();
        return [scalar!.CaretColumn, scalar.HasSelection() ? 1 : 0,
            scalar.HasSelection() ? scalar.GetSelectionFromColumn() : -1,
            scalar.HasSelection() ? scalar.GetSelectionToColumn() : -1];
    }

    private bool Valid() => draft != null && Current() && carets.SequenceEqual(Selection()) &&
        draft.Validate(true, target(), FieldText);

    public override void _Process(double delta)
    {
        microphone.Disabled = !CanOpen;
        if (draft == null)
        {
            if (inlineDetails!.Visible && (!Current() || inlineAudience!.Text != target())) Cancel();
            return;
        }
        if (!Valid()) { Cancel(); return; }
        RenderInline();
        if (draft.State == VoiceDraftState.Recording && draft.LimitReached) Finish();
    }

    private async void Start()
    {
        var pending = draft!;
        var operation = pending.StartAsync();
        RenderInline();
        await operation;
        if (draft != pending) return;
        if (!Valid()) { Cancel(); return; }
        if (!pending.Busy) Failed(pending.Message);
        else RenderInline();
    }

    private async void Finish()
    {
        if (!Valid()) { Cancel(); return; }
        var pending = draft!;
        var operation = pending.FinishAsync();
        RenderInline();
        await operation;
        if (draft != pending) return;
        if (!Valid()) { Cancel(); return; }
        if (pending.State != VoiceDraftState.Recognized || string.IsNullOrWhiteSpace(pending.Transcript))
        { Failed(pending.Message); return; }
        string text = pending.Transcript;
        try { text = normalize?.Invoke(text) ?? text; }
        catch (Exception) { Failed("Не удалось разобрать речь для этого поля. Введите текст вручную."); return; }
        if (!Valid()) { Cancel(); return; }
        if (string.IsNullOrWhiteSpace(text)) { Failed("Речь не распознана. Повторите запись или введите текст вручную."); return; }
        Insert(text);
    }

    private void Insert(string speech)
    {
        // Native edit operations retain the field's Undo and emit its normal edit notification.
        if (paragraph != null)
        {
            var edits = Enumerable.Range(0, paragraph.GetCaretCount()).Select(i =>
            {
                int fromLine = paragraph.HasSelection(i) ? paragraph.GetSelectionFromLine(i) : paragraph.GetCaretLine(i);
                int fromColumn = paragraph.HasSelection(i) ? paragraph.GetSelectionFromColumn(i) : paragraph.GetCaretColumn(i);
                int toLine = paragraph.HasSelection(i) ? paragraph.GetSelectionToLine(i) : fromLine;
                int toColumn = paragraph.HasSelection(i) ? paragraph.GetSelectionToColumn(i) : fromColumn;
                string left = VoiceText.Before(paragraph.GetLine(fromLine), fromColumn);
                string right = VoiceText.After(paragraph.GetLine(toLine), toColumn);
                return (Index: i, Line: fromLine, Column: fromColumn, Text: VoiceText.Separate(speech, left, right));
            }).OrderByDescending(e => e.Line).ThenByDescending(e => e.Column).ToArray();
            if (!RetireForWrite()) return;
            paragraph.BeginComplexOperation();
            foreach (var edit in edits) paragraph.InsertTextAtCaret(edit.Text, edit.Index);
            paragraph.EndComplexOperation();
        }
        else
        {
            string value = VoiceText.SingleLine(speech);
            int from = replaceValue ? 0 : scalar!.HasSelection() ? scalar.GetSelectionFromColumn() : scalar.CaretColumn;
            int to = replaceValue ? VoiceText.Length(FieldText) : scalar!.HasSelection() ? scalar.GetSelectionToColumn() : from;
            string left = VoiceText.Before(FieldText, from), right = VoiceText.After(FieldText, to);
            string inserted = replaceValue ? value.Trim() : VoiceText.Separate(value, left, right);
            if (scalar!.MaxLength > 0 && VoiceText.Length(left + inserted + right) > scalar.MaxLength)
            { Failed("Текст не помещается в поле. Введите более короткий текст вручную."); return; }
            if (!RetireForWrite()) return;
            scalar.Deselect();
            scalar.CaretColumn = from;
            // DeleteText schedules one deferred text_changed/Undo state, even for an empty range.
            scalar.DeleteText(from, to);
            scalar.InsertTextAtCaret(inserted);
        }
        inlineDetails!.Hide();
        field.GrabFocus();
    }

    private bool RetireForWrite()
    {
        string original = draft!.OriginalText, destination = draft.Target;
        EndCapture();
        bool unchanged = Current() && FieldText == original && target() == destination && carets.SequenceEqual(Selection());
        if (!unchanged && GodotObject.IsInstanceValid(inlineDetails)) inlineDetails!.Hide();
        return unchanged;
    }

    private void Failed(string message)
    {
        EndCapture();
        status.Text = message;
        status.TooltipText = compactStatus ? inlineAudience!.Text + "\n" + message : message;
        inlineDetails!.Show();
    }

    private void EndCapture()
    {
        draft?.Dispose();
        draft = null;
        if (active == this) active = null;
        if (GodotObject.IsInstanceValid(microphone))
        {
            microphone.Text = "Голос";
            microphone.TooltipText = DictationHint;
        }
        if (notifyingActive) { notifyingActive = false; activeChanged?.Invoke(false); }
    }

    private void Cancel()
    {
        EndCapture();
        if (GodotObject.IsInstanceValid(inlineDetails)) inlineDetails!.Hide();
    }

    public override void _ExitTree()
    {
        Cancel();
        if (GodotObject.IsInstanceValid(inlineDetails))
        {
            inlineDetails!.GetParent()?.RemoveChild(inlineDetails);
            inlineDetails.QueueFree();
        }
        if (GodotObject.IsInstanceValid(paragraph))
        {
            paragraph!.TextChanged -= Cancel;
            paragraph.TextSet -= Cancel;
            paragraph.DeselectOnFocusLossEnabled = wasDeselectOnFocusLoss;
        }
        if (GodotObject.IsInstanceValid(scalar))
        {
            scalar!.TextChanged -= ScalarEdited;
            scalar.DeselectOnFocusLossEnabled = wasDeselectOnFocusLoss;
        }
        if (GodotObject.IsInstanceValid(field)) field.TreeExiting -= Cancel;
    }
}
