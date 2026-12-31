using Godot;

namespace Nrtk;

internal enum NumericVoiceKind { Number, Seconds, Clock }

public partial class Workshop
{
    private FieldVoiceRow planNumberVoice = null!, propertyNumberVoice = null!;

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
