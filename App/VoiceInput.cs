using Godot;

namespace Nrtk;

/// <summary>On-demand dictation edits an ordinary draft; the field's own confirmation still applies.</summary>
public partial class VoiceInput : HBoxContainer
{
    private static VoiceInput? active;
    private TextEdit field = null!, preview = null!;
    private Func<bool> current = null!;
    private Func<string> target = null!;
    private Button microphone = null!, start = null!, stop = null!;
    private Label status = null!, clock = null!;
    private CheckBox replace = null!;
    private ConfirmationDialog? dialog;
    private Control? overlay;
    private VoiceDraft? draft;

    public static Action Attach(Control actions, TextEdit field, Func<bool> current, Func<string> target)
    {
        var input = new VoiceInput { field = field, current = current, target = target, Name = "VoiceInput" };
        input.microphone = AtlasUi.ActionButton("Голосом…", input.Open, AtlasAction.Secondary);
        input.microphone.Name = "VoiceOpen";
        input.microphone.TooltipText = "Русская диктовка в это поле. Передача текста подтверждается отдельно.";
        input.microphone.AccessibilityName = "Голосовой ввод в выбранное поле";
        input.microphone.CustomMinimumSize = new(112, 34);
        input.AddChild(input.microphone);
        actions.AddChild(input);
        field.TextChanged += input.Cancel;
        field.TextSet += input.Cancel;
        field.TreeExiting += input.Cancel;
        return input.Cancel;
    }

    private bool Current() => GodotObject.IsInstanceValid(field) && field.IsInsideTree() &&
        field.IsVisibleInTree() && field.Editable && current();

    private bool Valid()
    {
        if (draft == null) return false;
        // A dead scene must not be asked to read a disposed recipient or binding selector.
        if (!Current()) { draft.Dispose(); return false; }
        return draft.Validate(true, target(), field.Text);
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
        var assets = VoiceAssets.FromApplication(ProjectSettings.GlobalizePath("res://"),
            OS.GetExecutablePath(), OS.HasFeature("template"));
        Open(new VoiceSession(assets));
    }

    // The session parameter also permits synthetic UI checks without an OS device.
    internal void Open(VoiceSession session)
    {
        if (!Current()) { session.Dispose(); return; }
        // A second field cannot leave the first microphone or late transcript alive.
        if (GodotObject.IsInstanceValid(active)) active!.Cancel();
        active = this;
        draft = new VoiceDraft(session, target(), field.Text);
        dialog = new ConfirmationDialog
        {
            Name = "VoiceDraft", Title = "Голосовой ввод", OkButtonText = "Вставить в поле", CancelButtonText = "Отмена"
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
        stop = AtlasUi.ActionButton("Остановить", Finish, AtlasAction.Secondary);
        stop.Name = "VoiceStop";
        controls.AddChild(start);
        controls.AddChild(stop);
        clock = AtlasUi.Text("00:00 / 02:00", 15, AtlasUi.Ink, true);
        clock.Name = "VoiceElapsed";
        controls.AddChild(clock);
        body.AddChild(controls);
        status = AtlasUi.Text(draft.Message, 15, AtlasUi.Ink);
        status.Name = "VoiceStatus";
        status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        status.CustomMinimumSize = new(548, 58);
        body.AddChild(status);
        body.AddChild(AtlasUi.Text("Текст для вставки · можно исправить вручную", 15, AtlasUi.Ink, true));
        preview = new TextEdit
        {
            Name = "VoicePreview", CustomMinimumSize = new(548, 126),
            WrapMode = TextEdit.LineWrappingMode.Boundary, PlaceholderText = "Результат диктовки появится здесь…"
        };
        preview.AddThemeFontOverride("font", AtlasUi.Body);
        preview.AddThemeFontSizeOverride("font_size", 17);
        preview.AddThemeColorOverride("font_color", AtlasUi.Ink);
        preview.AddThemeColorOverride("caret_color", AtlasUi.Teal);
        preview.AddThemeColorOverride("selection_color", AtlasUi.Sage);
        preview.AddThemeColorOverride("font_selected_color", AtlasUi.Ink);
        var paper = new StyleBoxFlat { BgColor = AtlasUi.White, BorderColor = AtlasUi.Edge };
        paper.SetBorderWidthAll(1);
        paper.SetContentMarginAll(10);
        preview.AddThemeStyleboxOverride("normal", paper);
        body.AddChild(preview);
        replace = new CheckBox { Name = "VoiceReplace", Text = "Заменить прежний текст поля", Visible = field.Text.Length > 0 };
        body.AddChild(replace);
        var hint = AtlasUi.Text(field.Text.Length == 0
            ? "Русский · локально. Вставка не отправляет и не применяет текст."
            : "По умолчанию добавим текст с новой строки. Вставка не отправляет и не применяет его.", 14, AtlasUi.Muted);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        hint.CustomMinimumSize = new(548, 38);
        body.AddChild(hint);
        // Parent the nested dialog to the field's window so an existing modal keeps proper focus.
        overlay = new Control { Name = "VoiceOverlay", Size = field.GetWindow().Size };
        field.GetWindow().AddChild(overlay);
        var opened = dialog;
        opened.Canceled += () => { if (ReferenceEquals(dialog, opened)) Cancel(); };
        opened.Confirmed += () => { if (ReferenceEquals(dialog, opened)) Insert(); };
        opened.TreeExiting += () => { if (ReferenceEquals(dialog, opened)) Cancel(); };
        AtlasUi.ShowDialog(overlay, dialog, body, closeOnConfirm: false);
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
        if (pending.State == VoiceDraftState.Review) preview.Text = pending.Transcript;
        Render();
        preview.GrabFocus();
    }

    private void Render()
    {
        if (draft == null || !GodotObject.IsInstanceValid(dialog)) return;
        start.Disabled = draft.Busy;
        start.Text = draft.State == VoiceDraftState.Review ? "Записать заново" : "Начать запись";
        stop.Disabled = draft.State != VoiceDraftState.Recording;
        preview.Editable = !draft.Busy;
        replace.Disabled = draft.Busy;
        dialog!.GetOkButton().Disabled = draft.Busy || string.IsNullOrWhiteSpace(preview.Text);
        status.Text = draft.Message;
        var elapsed = draft.Elapsed;
        clock.Text = $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00} / 02:00";
    }

    private void Insert()
    {
        if (!Valid() || !draft!.TryInsert(preview.Text, replace.ButtonPressed,
            true, target(), field.Text, out string text)) { Cancel(); return; }
        Cancel();
        field.Text = text;
        field.SetCaretLine(field.GetLineCount() - 1);
        field.SetCaretColumn(field.GetLine(field.GetCaretLine()).Length);
        field.GrabFocus();
    }

    private void Cancel()
    {
        draft?.Dispose();
        draft = null;
        var closing = dialog;
        dialog = null;
        // Release the exclusive window immediately, before a second field opens this frame.
        if (GodotObject.IsInstanceValid(closing)) closing!.Hide();
        if (GodotObject.IsInstanceValid(overlay) && !overlay!.IsQueuedForDeletion()) overlay.QueueFree();
        overlay = null;
        if (active == this) active = null;
    }

    public override void _ExitTree() => Cancel();
}
