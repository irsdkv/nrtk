using Godot;

namespace Nrtk;

/// <summary>On-demand dictation edits an ordinary draft; the field's own confirmation still applies.</summary>
public partial class VoiceInput : HBoxContainer
{
    private static VoiceInput? active;
    private Control field = null!;
    private TextEdit? paragraph;
    private LineEdit? scalar;
    private TextEdit preview = null!;
    private Func<bool> current = null!;
    private Func<string> target = null!;
    private Func<bool>? canPrepare;
    private Func<string, string?>? suggest;
    private Button microphone = null!;
    private Label status = null!;
    private RichTextLabel? raw, proposed;
    private VBoxContainer? correction;
    private string? proposal;
    private string suggestionProblem = "", insertionProblem = "";
    private VoiceDraft? draft;

    private Action Bind(Control actions, Control field, Func<bool> current, Func<string> target,
        Func<string, string?>? suggest)
    {
        this.field = field;
        this.current = current;
        this.target = target;
        this.suggest = suggest;
        Name = "VoiceInput";
        microphone = AtlasUi.ActionButton("Голос", ToggleInline, AtlasAction.Secondary);
        microphone.Name = "VoiceOpen";
        microphone.TooltipText = "Русская диктовка в это поле. Передача текста подтверждается отдельно.";
        microphone.AccessibilityName = "Голосовой ввод в выбранное поле";
        microphone.CustomMinimumSize = new(72, 36);
        AddChild(microphone);
        actions.AddChild(this);
        field.TreeExiting += Cancel;
        return Cancel;
    }

    private string FieldText => paragraph?.Text ?? scalar!.Text;
    private void ScalarEdited(string text) => Cancel();

    private bool Attached => GodotObject.IsInstanceValid(this.field) && this.field.IsInsideTree() && IsVisibleInTree();
    private bool Current() => Attached && (paragraph?.Editable ?? scalar!.Editable) && current();
    private bool CanOpen => Current() || draft == null && Attached && canPrepare?.Invoke() == true;

    private bool Valid()
    {
        if (draft == null) return false;
        // A dead scene must not be asked to read a disposed recipient or binding selector.
        if (!Current()) { draft.Dispose(); return false; }
        return draft.Validate(true, target(), FieldText);
    }

    public override void _Process(double delta)
    {
        microphone.Disabled = !CanOpen;
        if (draft == null) return;
        if (!Valid()) { Cancel(); return; }
        RenderInline();
        if (draft.State == VoiceDraftState.Recording && draft.LimitReached) Finish();
    }

    private async void Start()
    {
        if (!Valid()) { Cancel(); return; }
        var pending = draft!;
        var operation = pending.StartAsync();
        RenderInline();
        await operation;
        if (draft == pending && Valid()) RenderInline();
    }

    private async void Finish()
    {
        if (!Valid()) { Cancel(); return; }
        var pending = draft!;
        var operation = pending.FinishAsync();
        RenderInline();
        await operation;
        if (draft != pending || !Valid()) return;
        if (pending.State == VoiceDraftState.Review)
        {
            if (raw != null)
            {
                raw.Text = "Распознано: " + pending.Transcript;
                raw.Visible = !string.IsNullOrWhiteSpace(pending.Transcript);
            }
            preview.Text = pending.Transcript;
        }
        RenderInline();
        preview.GrabFocus();
    }

    private void PreviewEdited()
    {
        insertionProblem = suggestionProblem = "";
        proposal = null;
        if (suggest != null && draft is { Busy: false })
        {
            try
            {
                string? value = suggest(preview.Text);
                if (!string.IsNullOrWhiteSpace(value) && value != preview.Text) proposal = value;
            }
            catch (Exception)
            {
                suggestionProblem = "Правка недоступна. Исправьте текст вручную.";
            }
            proposed!.Text = "Правка: " + proposal;
        }
        RenderInline();
    }

    private void Insert(bool replacing)
    {
        if (!Valid()) { Cancel(); return; }
        if (!draft!.TryInsert(preview.Text, replacing,
            true, target(), FieldText, out string text, singleLine: scalar != null))
        {
            if (scalar != null && preview.Text.IndexOfAny(['\r', '\n']) >= 0)
                insertionProblem = "Для этого поля нужна одна строка. Исправьте текст для вставки.";
            RenderInline();
            return;
        }
        Cancel();
        if (paragraph != null)
        {
            paragraph.Text = text;
            paragraph.SetCaretLine(paragraph.GetLineCount() - 1);
            paragraph.SetCaretColumn(paragraph.GetLine(paragraph.GetCaretLine()).Length);
        }
        else
        {
            scalar!.Text = text;
            scalar.CaretColumn = scalar.Text.Length;
            // LineEdit.Text does not emit its ordinary edit signal; submission remains separate.
            scalar.EmitSignal(LineEdit.SignalName.TextChanged, scalar.Text);
        }
        field.GrabFocus();
    }

    private void Cancel()
    {
        bool wasReview = draft != null;
        draft?.Dispose();
        draft = null;
        if (GodotObject.IsInstanceValid(inlineDetails)) inlineDetails!.Hide();
        if (GodotObject.IsInstanceValid(microphone)) microphone.Text = "Голос";
        if (active == this) active = null;
        if (wasReview) reviewActive?.Invoke(false);
    }

    public override void _ExitTree()
    {
        Cancel();
        if (GodotObject.IsInstanceValid(inlineDetails))
        {
            inlineDetails!.GetParent()?.RemoveChild(inlineDetails);
            inlineDetails.QueueFree();
        }
        // A shared numeric row may rebind while the old field remains in the editor.
        if (GodotObject.IsInstanceValid(paragraph))
        {
            paragraph!.TextChanged -= Cancel;
            paragraph.TextSet -= Cancel;
        }
        if (GodotObject.IsInstanceValid(scalar)) scalar!.TextChanged -= ScalarEdited;
        if (GodotObject.IsInstanceValid(field)) field.TreeExiting -= Cancel;
    }
}
