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
    private Func<string, string?>? suggest;
    private Button microphone = null!, start = null!, stop = null!;
    private Label status = null!, clock = null!;
    private RichTextLabel? raw, proposed;
    private VBoxContainer? correction;
    private string? proposal;
    private string suggestionProblem = "", insertionProblem = "";
    private CheckBox replace = null!;
    private ConfirmationDialog? dialog;
    private Control? overlay;
    private VoiceDraft? draft;

    public static Action Attach(Control actions, TextEdit field, Func<bool> current, Func<string> target,
        Func<string, string?>? suggest = null)
    {
        var input = new VoiceInput { paragraph = field };
        field.TextChanged += input.Cancel;
        field.TextSet += input.Cancel;
        return input.Bind(actions, field, current, target, suggest);
    }

    public static Action Attach(Control actions, LineEdit field, Func<bool> current, Func<string> target,
        Func<string, string?>? suggest = null)
    {
        var input = new VoiceInput { scalar = field };
        field.TextChanged += input.ScalarEdited;
        return input.Bind(actions, field, current, target, suggest);
    }

    private Action Bind(Control actions, Control field, Func<bool> current, Func<string> target,
        Func<string, string?>? suggest)
    {
        this.field = field;
        this.current = current;
        this.target = target;
        this.suggest = suggest;
        Name = "VoiceInput";
        microphone = AtlasUi.ActionButton(inlineHost == null ? "Голосом…" : "Голос",
            inlineHost == null ? Open : ToggleInline, AtlasAction.Secondary);
        microphone.Name = "VoiceOpen";
        microphone.TooltipText = "Русская диктовка в это поле. Передача текста подтверждается отдельно.";
        microphone.AccessibilityName = "Голосовой ввод в выбранное поле";
        microphone.CustomMinimumSize = inlineHost == null ? new(112, 34) : new(72, 36);
        AddChild(microphone);
        actions.AddChild(this);
        field.TreeExiting += Cancel;
        return Cancel;
    }

    private string FieldText => paragraph?.Text ?? scalar!.Text;
    private void ScalarEdited(string text) => Cancel();

    private bool Current() => GodotObject.IsInstanceValid(field) && field.IsInsideTree() &&
        (inlineHost == null ? field.IsVisibleInTree() : IsVisibleInTree()) &&
        (paragraph?.Editable ?? scalar!.Editable) && current();

    private bool Valid()
    {
        if (draft == null) return false;
        // A dead scene must not be asked to read a disposed recipient or binding selector.
        if (!Current()) { draft.Dispose(); return false; }
        return draft.Validate(true, target(), FieldText);
    }

    public override void _Process(double delta)
    {
        microphone.Disabled = !Current();
        if (draft == null) return;
        if (!Valid()) { Cancel(); return; }
        Render();
        if (draft.State == VoiceDraftState.Recording && draft.LimitReached) Finish();
    }

    private void Open()
    {
        if (!Current()) return;
        Open(CreateVoiceSession());
    }

    // The session parameter also permits synthetic UI checks without an OS device.
    internal void Open(VoiceSession session)
    {
        if (!Current()) { session.Dispose(); return; }
        // A second field cannot leave the first microphone or late transcript alive.
        if (GodotObject.IsInstanceValid(active)) active!.Cancel();
        active = this;
        draft = new VoiceDraft(session, target(), FieldText);
        proposal = null;
        suggestionProblem = insertionProblem = "";
        dialog = new ConfirmationDialog
        {
            Name = "VoiceDraft", Title = "Голосовой ввод",
            OkButtonText = scalar == null ? "Вставить в поле" : FieldText.Length == 0 ? "Вставить значение" : "Заменить значение",
            CancelButtonText = "Отмена"
        };
        var body = new VBoxContainer { CustomMinimumSize = new(548, 0) };
        body.AddThemeConstantOverride("separation", 8);
        var audience = AtlasUi.Text(draft.Target, 15, AtlasUi.Teal, true);
        audience.Name = "VoiceTarget";
        audience.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        audience.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        audience.TooltipText = draft.Target;
        var audienceScroll = new ScrollContainer
        {
            Name = "VoiceAudience", CustomMinimumSize = new(548, 70),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        audienceScroll.AddChild(audience);
        AtlasUi.StyleDetails(audienceScroll, "Адресаты и поле голосового ввода");
        body.AddChild(audienceScroll);
        var controls = new HBoxContainer();
        controls.AddThemeConstantOverride("separation", 10);
        start = AtlasUi.ActionButton("Начать запись", Start, AtlasAction.Secondary);
        start.Name = "VoiceStart";
        start.CustomMinimumSize = new(180, 42);
        start.AddThemeFontSizeOverride("font_size", 16);
        AtlasUi.Paint(start, AtlasAction.Primary, 12);
        stop = AtlasUi.ActionButton("Остановить", Finish, AtlasAction.Secondary);
        stop.Name = "VoiceStop";
        stop.CustomMinimumSize = new(148, 42);
        stop.AddThemeFontSizeOverride("font_size", 16);
        AtlasUi.Paint(stop, AtlasAction.Secondary, 12);
        controls.AddChild(start);
        controls.AddChild(stop);
        clock = AtlasUi.Text("00:00 / 02:00", 15, AtlasUi.Ink, true);
        clock.Name = "VoiceElapsed";
        clock.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        clock.HorizontalAlignment = HorizontalAlignment.Right;
        controls.AddChild(clock);
        body.AddChild(controls);
        status = AtlasUi.Text(draft.Message, 15, AtlasUi.Ink);
        status.Name = "VoiceStatus";
        status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        status.CustomMinimumSize = new(548, 58);
        body.AddChild(status);
        if (scalar != null)
        {
            var original = AtlasUi.DialogText(548, 36);
            original.Name = "VoiceOriginalValue";
            original.Text = "Текущее значение: " + (FieldText.Length == 0 ? "пусто" : FieldText);
            body.AddChild(original);
        }
        raw = null;
        correction = null;
        if (suggest != null)
        {
            raw = AtlasUi.DialogText(548, 48);
            raw.Name = "VoiceRaw";
            raw.Visible = false;
            body.AddChild(raw);
            correction = new VBoxContainer { Name = "VoiceCorrection", Visible = false };
            correction.AddThemeConstantOverride("separation", 4);
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 8);
            proposed = AtlasUi.DialogText(366, 48);
            proposed.Name = "VoiceSuggestion";
            proposed.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(proposed);
            var use = AtlasUi.ActionButton("Взять правку", () =>
            {
                if (proposal == null || !Valid() || draft!.Busy) return;
                preview.Text = proposal;
                preview.GrabFocus();
            }, AtlasAction.Secondary);
            use.Name = "VoiceUseSuggestion";
            use.CustomMinimumSize = new(170, 34);
            row.AddChild(use);
            correction.AddChild(row);
            correction.AddChild(AtlasUi.Text("«Взять правку» меняет только текст для вставки.", 14, AtlasUi.Muted));
            body.AddChild(correction);
        }
        body.AddChild(AtlasUi.Text("Текст для вставки · можно исправить вручную", 15, AtlasUi.Ink, true));
        preview = new TextEdit
        {
            Name = "VoicePreview", CustomMinimumSize = new(548, scalar == null ? 126 : 88),
            WrapMode = TextEdit.LineWrappingMode.Boundary, PlaceholderText = "Результат диктовки появится здесь…"
        };
        preview.AddThemeFontOverride("font", AtlasUi.Body);
        preview.AddThemeFontSizeOverride("font_size", 17);
        preview.AddThemeColorOverride("font_color", AtlasUi.Ink);
        preview.AddThemeColorOverride("font_placeholder_color", AtlasUi.Muted);
        preview.AddThemeColorOverride("font_readonly_color", AtlasUi.Muted);
        preview.AddThemeColorOverride("caret_color", AtlasUi.Teal);
        preview.AddThemeColorOverride("selection_color", AtlasUi.Sage);
        preview.AddThemeColorOverride("font_selected_color", AtlasUi.Ink);
        var paper = new StyleBoxFlat { BgColor = AtlasUi.White, BorderColor = AtlasUi.Edge };
        paper.SetBorderWidthAll(1);
        paper.SetContentMarginAll(10);
        preview.AddThemeStyleboxOverride("normal", paper);
        preview.AddThemeStyleboxOverride("read_only", paper);
        preview.TextChanged += PreviewEdited;
        preview.TextSet += PreviewEdited;
        body.AddChild(preview);
        replace = new CheckBox { Name = "VoiceReplace", Text = "Заменить прежний текст поля", Visible = scalar == null && FieldText.Length > 0 };
        replace.AddThemeFontOverride("font", AtlasUi.Body);
        replace.AddThemeFontSizeOverride("font_size", 15);
        replace.AddThemeColorOverride("font_color", AtlasUi.Ink);
        replace.AddThemeColorOverride("font_focus_color", AtlasUi.Ink);
        replace.AddThemeColorOverride("font_hover_color", AtlasUi.Teal);
        replace.AddThemeColorOverride("font_pressed_color", AtlasUi.Ink);
        replace.AddThemeColorOverride("font_hover_pressed_color", AtlasUi.Ink);
        replace.AddThemeColorOverride("font_disabled_color", AtlasUi.Muted);
        body.AddChild(replace);
        var hint = AtlasUi.Text(scalar != null
            ? "Вставка заменит значение поля. Затем подтвердите изменение обычным способом."
            : FieldText.Length == 0
            ? "Русский · локально. Вставка не отправляет и не применяет текст."
            : "По умолчанию добавим текст с новой строки. Вставка не отправляет и не применяет его.", 14, AtlasUi.Muted);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        hint.CustomMinimumSize = new(548, 38);
        body.AddChild(hint);
        // Parent the nested dialog to the field's window so an existing modal keeps proper focus.
        overlay = new Control { Name = "VoiceOverlay", Size = field.GetWindow().Size };
        field.GetWindow().AddChild(overlay);
        var opened = dialog;
        var viewport = GetTree().Root;
        void Center()
        {
            if (ReferenceEquals(dialog, opened) && opened.Visible) opened.MoveToCenter();
        }
        opened.Canceled += () => { if (ReferenceEquals(dialog, opened)) Cancel(); };
        opened.Confirmed += () => { if (ReferenceEquals(dialog, opened)) Insert(); };
        opened.TreeExiting += () =>
        {
            viewport.SizeChanged -= Center;
            if (ReferenceEquals(dialog, opened)) Cancel();
        };
        opened.SizeChanged += Center;
        viewport.SizeChanged += Center;
        AtlasUi.ShowDialog(overlay, dialog, body, closeOnConfirm: false);
        Center();
        Render();
        start.GrabFocus();
    }

    private async void Start()
    {
        if (!Valid()) { Cancel(); return; }
        var pending = draft!;
        var operation = pending.StartAsync();
        Render();
        await operation;
        if (draft == pending && Valid()) Render();
    }

    private async void Finish()
    {
        if (!Valid()) { Cancel(); return; }
        var pending = draft!;
        var operation = pending.FinishAsync();
        Render();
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
        Render();
        preview.GrabFocus();
    }

    private void Render()
    {
        if (inlineHost != null) { RenderInline(); return; }
        if (draft == null || !GodotObject.IsInstanceValid(dialog)) return;
        start.Disabled = draft.Busy;
        start.Text = draft.State == VoiceDraftState.Review ? "Записать заново" : "Начать запись";
        stop.Disabled = draft.State != VoiceDraftState.Recording;
        preview.Editable = !draft.Busy;
        replace.Disabled = draft.Busy;
        if (correction != null) correction.Visible = !draft.Busy && proposal != null;
        dialog!.GetOkButton().Disabled = draft.Busy || string.IsNullOrWhiteSpace(preview.Text);
        status.Text = insertionProblem.Length > 0 ? insertionProblem : suggestionProblem.Length > 0 ? suggestionProblem : draft.Message;
        var elapsed = draft.Elapsed;
        clock.Text = $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00} / 02:00";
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
            proposed!.Text = (inlineHost == null ? "Предлагаемая правка: " : "Правка: ") + proposal;
        }
        Render();
    }

    private void Insert() => Insert(replace.ButtonPressed);

    private void Insert(bool replacing)
    {
        if (!Valid()) { Cancel(); return; }
        if (!draft!.TryInsert(preview.Text, replacing,
            true, target(), FieldText, out string text, singleLine: scalar != null))
        {
            if (scalar != null && preview.Text.IndexOfAny(['\r', '\n']) >= 0)
                insertionProblem = "Для этого поля нужна одна строка. Исправьте текст для вставки.";
            Render();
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
        bool wasInlineReview = inlineHost != null && draft != null;
        draft?.Dispose();
        draft = null;
        if (GodotObject.IsInstanceValid(inlineDetails)) inlineDetails!.Hide();
        if (inlineHost != null && GodotObject.IsInstanceValid(microphone)) microphone.Text = "Голос";
        var closing = dialog;
        dialog = null;
        // Release the exclusive window immediately, before a second field opens this frame.
        if (GodotObject.IsInstanceValid(closing)) closing!.Hide();
        if (GodotObject.IsInstanceValid(overlay) && !overlay!.IsQueuedForDeletion()) overlay.QueueFree();
        overlay = null;
        if (active == this) active = null;
        if (wasInlineReview) reviewActive?.Invoke(false);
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
