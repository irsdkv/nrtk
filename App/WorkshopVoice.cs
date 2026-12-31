using Godot;

namespace Nrtk;

internal enum NumericVoiceKind { Number, Seconds, Clock }

public partial class Workshop
{
    private FieldVoiceRow planNumberVoice = null!, propertyNumberVoice = null!;
    private FieldVoiceRow buildNameVoice = null!, planNameVoice = null!;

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

    private void RegisterPlanText(Control field, string label, Func<string, string?>? normalize = null,
        Func<string>? detail = null)
    {
        planNumberVoice.Register(field, label, () =>
        {
            var source = scenario;
            int capturedSide = side, capturedTab = tab;
            string? capturedPerson = person;
            string suffix = detail?.Invoke() ?? "";
            string context = $"{label} · сторона «{TeamPresentation.Name(Side)}»" +
                (tab == 0 || string.IsNullOrEmpty(person) ? "" : $" · участник «{person}»") +
                (suffix.Length == 0 ? "" : " · " + suffix);
            return (() => ReferenceEquals(source, scenario) && capturedSide == side && capturedTab == tab &&
                capturedPerson == person && suffix == (detail?.Invoke() ?? ""), context);
        }, normalize);
    }

    private void RegisterPropertyText(Control field, string label)
    {
        propertyNumberVoice.Register(field, label, () =>
        {
            var source = draft;
            string subject = SettingsSubject();
            return (() => ReferenceEquals(source, draft) && subject == SettingsSubject(),
                $"{label} · сборка «{draft.Id}» · {subject}");
        });
    }

}
