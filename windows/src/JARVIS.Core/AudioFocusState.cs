namespace JARVIS.Core;

/// <summary>
/// Pure state machine for per-app audio focus muting.
/// Ensures manual Unmute always overrides an active voice-session auto-mute,
/// and starting a fresh voice session re-arms auto-mute cleanly.
/// </summary>
public sealed class AudioFocusState
{
    private bool voiceHold;
    private bool manualHold;
    private bool voiceOverridden;

    public bool IsManualMuted => manualHold;
    public bool IsVoiceMuted => voiceHold && !voiceOverridden;
    public bool IsMutingOthers => manualHold || (voiceHold && !voiceOverridden);

    /// <summary>Updates automatic mute state for an active voice session and returns the effective mute state.</summary>
    public bool SetVoiceMute(bool on)
    {
        if (on)
        {
            voiceHold = true;
            voiceOverridden = false;
        }
        else
        {
            voiceHold = false;
            voiceOverridden = false;
        }
        return IsMutingOthers;
    }

    /// <summary>
    /// User-triggered toggle (hotkey, button, or tray item).
    /// Always unmutes immediately if anything (manual or voice session) is currently muting other apps.
    /// </summary>
    public bool ToggleUserMute()
    {
        if (IsMutingOthers)
        {
            manualHold = false;
            if (voiceHold) voiceOverridden = true;
        }
        else
        {
            manualHold = true;
            voiceOverridden = false;
        }
        return IsMutingOthers;
    }

    public void ClearAll()
    {
        voiceHold = false;
        manualHold = false;
        voiceOverridden = false;
    }
}
