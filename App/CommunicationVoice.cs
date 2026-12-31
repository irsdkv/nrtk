using Godot;

namespace Nrtk;

public partial class Battle
{
    private Action? cancelCommunicationVoice;

    private void AttachBattleInputVoice(TextEdit field, Func<bool> current, Func<string> target,
        Func<string, string?> suggest, Action reveal, Action<bool> reviewActive)
    {
        cancelCommunicationVoice?.Invoke();
        foreach (var child in battleVoiceMicHost.GetChildren())
        {
            battleVoiceMicHost.RemoveChild(child);
            child.QueueFree();
        }
        cancelCommunicationVoice = VoiceInput.Attach(battleVoiceMicHost, battleVoiceReviewHost,
            field, current, target, suggest, reveal, reviewActive);
    }

    private void CancelCommunicationVoice() => cancelCommunicationVoice?.Invoke();
}
