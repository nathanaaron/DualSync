using System.Runtime.InteropServices;

namespace HueDualSync.Core;

public enum DisplayState { Off = 0, On = 1, Dimmed = 2 }

public enum DisplayAction { None, StartSync, StopSync }

/// <summary>
/// Decides what to do when Windows reports a display power change. Only real changes count: the state
/// Windows reports right after registering (i.e. at app start) is just remembered.
/// </summary>
public sealed class DisplayStateTracker
{
    private DisplayState? _last;
    public DisplayState? Current => _last;

    public DisplayAction Update(DisplayState state, bool startWhenOn, bool stopWhenOff)
    {
        var prev = _last;
        _last = state;
        if (prev is null || prev == state) return DisplayAction.None;
        if (state == DisplayState.On && prev == DisplayState.Off && startWhenOn) return DisplayAction.StartSync;
        if (state == DisplayState.Off && stopWhenOff) return DisplayAction.StopSync;
        return DisplayAction.None;
    }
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
