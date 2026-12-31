using Godot;

namespace Nrtk;

public partial class VoiceInput
{
    private Control inlineHost = null!;
    private Action? reveal;
    private Action<bool>? activeChanged;
    private VBoxContainer? inlineDetails;
    private RichTextLabel? inlineAudience;
    private Label status = null!;
    private Func<VoiceSession> inlineSessionFactory = CreateVoiceSession;

    public static Action Attach(Control micHost, Control statusHost, TextEdit field,
        Func<bool> current, Func<string> target, Func<string, string?>? normalize = null,
        Action? reveal = null, Action<bool>? activeChanged = null, Func<bool>? canPrepare = null)
    {
        var input = new VoiceInput { paragraph = field, inlineHost = statusHost, reveal = reveal,
            activeChanged = activeChanged, canPrepare = canPrepare, wasDeselectOnFocusLoss = field.DeselectOnFocusLossEnabled };
        field.DeselectOnFocusLossEnabled = false;
        field.TextChanged += input.Cancel;
        field.TextSet += input.Cancel;
        return input.Bind(micHost, field, current, target, normalize);
    }

    public static Action Attach(Control micHost, Control statusHost, LineEdit field,
        Func<bool> current, Func<string> target, Func<string, string?>? normalize = null,
        Action? reveal = null, Action<bool>? activeChanged = null, bool replaceValue = false)
    {
        var input = new VoiceInput { scalar = field, inlineHost = statusHost, reveal = reveal,
            activeChanged = activeChanged, replaceValue = replaceValue, wasDeselectOnFocusLoss = field.DeselectOnFocusLossEnabled };
        field.DeselectOnFocusLossEnabled = false;
        field.TextChanged += input.ScalarEdited;
        return input.Bind(micHost, field, current, target, normalize);
    }

    private static VoiceSession CreateVoiceSession() => new(VoiceAssets.FromApplication(
        ProjectSettings.GlobalizePath("res://"), OS.GetExecutablePath(), OS.HasFeature("template")));

    private void ToggleInline()
    {
        if (draft?.State == VoiceDraftState.Recording) { reveal?.Invoke(); Finish(); return; }
        if (draft is { Busy: true }) return;
        reveal?.Invoke();
        if (!Current()) return;
        if (GodotObject.IsInstanceValid(active)) active!.Cancel();
        carets = Selection();
        draft = new VoiceDraft(inlineSessionFactory(), target(), FieldText);
        active = this;
        inlineAudience!.Text = inlineAudience.TooltipText = draft.Target;
        inlineDetails!.Show();
        notifyingActive = true;
        activeChanged?.Invoke(true);
        if (!Valid()) { Cancel(); return; }
        Start();
    }

    private void BuildInline()
    {
        // One synchronous, stable root lets its owner lay out status/errors without hiding the field.
        inlineDetails = new VBoxContainer { Name = "VoiceStatusRoot", Visible = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        inlineDetails.AddThemeConstantOverride("separation", 4);
        inlineAudience = AtlasUi.DialogText(0, 34);
        inlineAudience.Name = "VoiceTarget";
        inlineAudience.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        inlineAudience.AddThemeFontSizeOverride("normal_font_size", 13);
        inlineAudience.AddThemeColorOverride("default_color", AtlasUi.Teal);
        inlineDetails.AddChild(inlineAudience);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        status = AtlasUi.Text("", 13, AtlasUi.Ink);
        status.Name = "VoiceStatus";
        status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        status.MaxLinesVisible = 2;
        status.CustomMinimumSize = new(0, 38);
        status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(status);
        var cancel = AtlasUi.ActionButton("Отмена", Cancel, AtlasAction.Secondary);
        cancel.Name = "VoiceCancel";
        cancel.CustomMinimumSize = new(0, 34);
        cancel.AddThemeFontSizeOverride("font_size", 13);
        row.AddChild(cancel);
        inlineDetails.AddChild(row);
        inlineHost.AddChild(inlineDetails);
    }

    private void RenderInline()
    {
        if (draft == null) return;
        bool recording = draft.State == VoiceDraftState.Recording;
        microphone.Text = recording ? "Стоп" : "Ждите";
        microphone.Disabled = !Current() || draft.Busy && !recording;
        microphone.TooltipText = recording ? "Остановить и вставить речь в поле" : "Подготовка или распознавание; можно отменить";
        var elapsed = draft.Elapsed;
        status.Text = recording ? $"Запись {(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00} / 02:00 · нажмите «Стоп»." : draft.Message;
        status.TooltipText = status.Text;
    }
}
