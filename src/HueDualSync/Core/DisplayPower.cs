using System.Runtime.InteropServices;

namespace HueDualSync.Core;

public enum DisplayState { Off = 0, On = 1, Dimmed = 2 }

public enum DisplayChange { None, TurnedOn, TurnedOff }

/// <summary>
/// Turns Windows' display power reports into real changes: the state reported right after registering
/// (i.e. at app start) is only remembered, repeats are ignored, and dimmed → on is not "turned on".
/// </summary>
public sealed class DisplayStateTracker
{
    private DisplayState? _last;
    public DisplayState? Current => _last;

    public DisplayChange Update(DisplayState state)
    {
        var prev = _last;
        _last = state;
        if (prev is null || prev == state) return DisplayChange.None;
        if (state == DisplayState.On && prev == DisplayState.Off) return DisplayChange.TurnedOn;
        if (state == DisplayState.Off) return DisplayChange.TurnedOff;
        return DisplayChange.None;
    }
}

/// <summary>What to do for a display change, from the user's options.</summary>
/// <param name="Lights">Switch the lights on (true) or off (false), or leave them (null).</param>
public readonly record struct DisplayPlan(bool StartSync, bool StopSync, bool? Lights)
{
    public static DisplayPlan For(DisplayChange change, AppSettings o, bool syncing)
    {
        switch (change)
        {
            case DisplayChange.TurnedOn:
                bool start = o.StartWhenDisplayOn && !syncing;
                // syncing switches the lights on by itself
                return new(start, false, o.LightsOnWhenDisplayOn && !start && !syncing ? true : null);
            case DisplayChange.TurnedOff:
                // lights can't be switched off while streaming (the stream overrides it), so stop first
                bool stop = syncing && (o.StopWhenDisplayOff || o.LightsOffWhenDisplayOff);
                return new(false, stop, o.LightsOffWhenDisplayOff ? false : null);
            default:
                return default;
        }
    }
}

public enum DisplaySource { Windows, Tv }

public static class DisplaySources
{
    /// <summary>
    /// Whether a change from one source should be acted on. While the TV is known to be off, Windows waking
    /// the display (e.g. a mouse nudge) must not turn the lights on: nobody is watching.
    /// </summary>
    public static bool Accept(DisplaySource source, DisplayChange change, DisplayState? tv) =>
        change != DisplayChange.None &&
        !(source == DisplaySource.Windows && change == DisplayChange.TurnedOn && tv == DisplayState.Off);
}

/// <summary>Windows display on/off notifications for a window (WM_POWERBROADCAST / GUID_CONSOLE_DISPLAY_STATE).</summary>
public static class DisplayPower
{
    public const int WM_POWERBROADCAST = 0x0218;
    private const int PBT_POWERSETTINGCHANGE = 0x8013;
    private static Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, int flags);

    [DllImport("user32.dll")]
    private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

    public static IntPtr Register(IntPtr hwnd) => RegisterPowerSettingNotification(hwnd, ref ConsoleDisplayState, 0 /* DEVICE_NOTIFY_WINDOW_HANDLE */);

    public static void Unregister(IntPtr registration)
    {
        if (registration != IntPtr.Zero) UnregisterPowerSettingNotification(registration);
    }

    /// <summary>The display state carried by a WM_POWERBROADCAST message, if it is one.</summary>
    public static DisplayState? Parse(ref Message m)
    {
        if (m.Msg != WM_POWERBROADCAST || (int)m.WParam != PBT_POWERSETTINGCHANGE || m.LParam == IntPtr.Zero) return null;
        // POWERBROADCAST_SETTING: GUID PowerSetting; DWORD DataLength; UCHAR Data[]
        var guid = Marshal.PtrToStructure<Guid>(m.LParam);
        if (guid != ConsoleDisplayState) return null;
        return (DisplayState)Marshal.ReadInt32(m.LParam, 20);
    }
}
