using Godot;

namespace Nrtk;

public partial class VoiceInput
{
    private Control inlineHost = null!;
    private Action? reveal;
    private Action<bool>? reviewActive;
    private VBoxContainer? inlineDetails;
    private RichTextLabel? inlineAudience;
    private Button? inlineAdd, inlineReplace;
    private Func<VoiceSession> inlineSessionFactory = CreateVoiceSession;

    public static Action Attach(Control micHost, Control reviewHost, TextEdit field,
        Func<bool> current, Func<string> target, Func<string, string?>? suggest = null,
        Action? reveal = null, Action<bool>? reviewActive = null, Func<bool>? canPrepare = null)
    {
        var input = new VoiceInput { paragraph = field, inlineHost = reviewHost, reveal = reveal, reviewActive = reviewActive, canPrepare = canPrepare };
        field.TextChanged += input.Cancel;
        field.TextSet += input.Cancel;
        return input.Bind(micHost, field, current, target, suggest);
    }

    public static Action Attach(Control micHost, Control reviewHost, LineEdit field,
        Func<bool> current, Func<string> target, Func<string, string?>? suggest = null,
        Action? reveal = null, Action<bool>? reviewActive = null)
    {
        var input = new VoiceInput { scalar = field, inlineHost = reviewHost, reveal = reveal, reviewActive = reviewActive };
        field.TextChanged += input.ScalarEdited;
        return input.Bind(micHost, field, current, target, suggest);
    }

    private static VoiceSession CreateVoiceSession() => new(VoiceAssets.FromApplication(
        ProjectSettings.GlobalizePath("res://"), OS.GetExecutablePath(), OS.HasFeature("template")));

    private void ToggleInline()
    {
        if (draft?.State == VoiceDraftState.Recording) { reveal?.Invoke(); Finish(); return; }
        if (draft is { Busy: true }) return;
        reveal?.Invoke();
        if (!Current()) return;
        bool opening = draft == null;
        if (opening)
        {
            if (GodotObject.IsInstanceValid(active)) active!.Cancel();
            active = this;
            draft = new VoiceDraft(inlineSessionFactory(), target(), FieldText);
            BuildInline();
            inlineAudience!.Text = inlineAudience.TooltipText = draft.Target;
            preview.Text = "";
            if (raw != null) { raw.Text = ""; raw.Hide(); }
            proposal = null;
            suggestionProblem = insertionProblem = "";
        }
        inlineDetails!.Show();
        if (opening) reviewActive?.Invoke(true);
        Start();
    }

    private void BuildInline()
    {
        if (inlineDetails != null) return;
        inlineDetails = new VBoxContainer { Name = "VoiceReview", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        inlineDetails.AddThemeConstantOverride("separation", 4);
        var audience = inlineAudience = AtlasUi.DialogText(0, 34);
        audience.Name = "VoiceTarget";
        audience.Text = draft!.Target;
        audience.TooltipText = draft.Target;
        audience.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        audience.AddThemeFontSizeOverride("normal_font_size", 14);
        audience.AddThemeColorOverride("default_color", AtlasUi.Teal);
        inlineDetails.AddChild(audience);
        status = AtlasUi.Text("", 14, AtlasUi.Ink);
        status.Name = "VoiceStatus";
        status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        status.MaxLinesVisible = 2;
        status.CustomMinimumSize = new(0, 34);
        inlineDetails.AddChild(status);
        var scroll = new ScrollContainer
        {
            Name = "VoiceInlineScroll", CustomMinimumSize = new(0, 110),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true
        };
        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 4);
        scroll.AddChild(body);
        inlineDetails.AddChild(scroll);
        if (suggest != null)
        {
            correction = new VBoxContainer { Name = "VoiceCorrection", Visible = false };
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 4);
            proposed = AtlasUi.DialogText(0, 34);
            proposed.Name = "VoiceSuggestion";
            proposed.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            proposed.AddThemeFontSizeOverride("normal_font_size", 14);
            row.AddChild(proposed);
            var use = InlineButton("Взять правку", "VoiceUseSuggestion", () =>
            {
                if (proposal == null || !Valid() || draft!.Busy) return;
                preview.Text = proposal;
                preview.GrabFocus();
            });
            use.TooltipText = "Перенести предложенную правку в редактируемый текст. Ничего не отправляется.";
            row.AddChild(use);
            correction.AddChild(row);
            body.AddChild(correction);
        }
        preview = new TextEdit
        {
            Name = "VoicePreview",
            SizeFlagsHorizontal = SizeFlags.ExpandFill, WrapMode = TextEdit.LineWrappingMode.Boundary,
            PlaceholderText = "Распознанный текст · можно исправить"
        };
        var paper = new StyleBoxFlat { BgColor = AtlasUi.White, BorderColor = AtlasUi.Edge };
        paper.SetBorderWidthAll(1);
        paper.SetContentMarginAll(6);
        preview.AddThemeStyleboxOverride("normal", paper);
        preview.AddThemeStyleboxOverride("read_only", paper);
        preview.AddThemeFontOverride("font", AtlasUi.Body);
        preview.AddThemeFontSizeOverride("font_size", 15);
        preview.CustomMinimumSize = new(0, Math.Max(80, preview.GetLineHeight() * 3 + 12));
        preview.AddThemeColorOverride("font_color", AtlasUi.Ink);
        preview.AddThemeColorOverride("font_placeholder_color", AtlasUi.Muted);
        preview.AddThemeColorOverride("font_readonly_color", AtlasUi.Muted);
        preview.AddThemeColorOverride("caret_color", AtlasUi.Teal);
        preview.AddThemeColorOverride("selection_color", AtlasUi.Sage);
        preview.AddThemeColorOverride("font_selected_color", AtlasUi.Ink);
        preview.TextChanged += PreviewEdited;
        preview.TextSet += PreviewEdited;
        body.AddChild(preview);
        raw = AtlasUi.DialogText(0, 32);
        raw.Name = "VoiceRaw";
        raw.Visible = false;
        raw.AddThemeFontSizeOverride("normal_font_size", 13);
        body.AddChild(raw);
        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 6);
        inlineAdd = InlineButton("Вставить", "VoiceInsert", () => Insert(scalar != null));
        inlineReplace = InlineButton("Заменить", "VoiceReplace", () => Insert(true));
        var cancel = InlineButton("Отмена", "VoiceCancel", Cancel);
        foreach (var button in new[] { inlineAdd, inlineReplace, cancel })
        {
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            actions.AddChild(button);
        }
        inlineDetails.AddChild(actions);
        inlineHost.AddChild(inlineDetails);
    }

    private static Button InlineButton(string text, string name, Action action)
    {
        var button = AtlasUi.ActionButton(text, action, AtlasAction.Secondary);
        button.Name = name;
        button.CustomMinimumSize = new(0, 32);
        button.AddThemeFontSizeOverride("font_size", 14);
        AtlasUi.Paint(button, AtlasAction.Secondary, 8);
        return button;
    }

    private void RenderInline()
    {
        if (draft == null || inlineDetails == null) return;
        bool recording = draft.State == VoiceDraftState.Recording;
        microphone.Text = recording ? "Стоп" : draft.Busy ? "Ждите" : "Ещё раз";
        microphone.Disabled = !Current() || draft.Busy && !recording;
        microphone.TooltipText = recording ? "Остановить запись и распознать речь" : "Записать голосом в выбранное поле";
        preview.Editable = !draft.Busy;
        bool ready = !draft.Busy && !string.IsNullOrWhiteSpace(preview.Text);
        inlineAdd!.Visible = !draft.Busy;
        inlineReplace!.Visible = !draft.Busy && scalar == null && draft.OriginalText.Length > 0;
        inlineAdd.Disabled = inlineReplace.Disabled = !ready;
        inlineAdd.Text = scalar != null ? "Подставить" : draft.OriginalText.Length == 0 ? "Вставить" : "Добавить";
        if (correction != null) correction.Visible = !draft.Busy && proposal != null;
        if (raw != null) raw.Visible = !draft.Busy && draft.Transcript.Length > 0 && preview.Text != draft.Transcript;
        var elapsed = draft.Elapsed;
        string message = recording ? $"Запись {(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00} / 02:00 · «Стоп» по завершении."
            : draft.Message;
        status.Text = insertionProblem.Length > 0 ? insertionProblem : suggestionProblem.Length > 0 ? suggestionProblem : message;
        status.TooltipText = status.Text;
    }
}
