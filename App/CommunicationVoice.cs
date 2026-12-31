using Godot;

namespace Nrtk;

public partial class Battle
{
    private Action? cancelCommunicationVoice;

    partial void AttachCommunicationVoice(Control actions, TextEdit text, Func<bool> current, Func<string> target,
        Func<string, string?> suggest)
    {
        cancelCommunicationVoice?.Invoke();
        cancelCommunicationVoice = VoiceInput.Attach(actions, text, current, target, suggest);
    }

    partial void CancelCommunicationVoice() => cancelCommunicationVoice?.Invoke();
}
