using LiteWall.Interop;

namespace LiteWall.Services;

public readonly record struct DaemonState(
    bool IsRunning,
    bool IsPaused,
    bool IsWaitingForFullscreenExit,
    int ActiveSlideshowCount);

public static class IpcProtocol
{
    public const string DaemonWindowClassName = "LiteWall_Daemon_MessageWindow";
    public const string DaemonMutexName = @"Local\LiteWall_Daemon_Mutex";
    public const string UiMutexName = @"Local\LiteWall_UI_Mutex";
    public const string UiActivateEventName = @"Local\LiteWall_UI_Activate_Event";

    // WM_APP = 0x8000
    private const uint WmApp = 0x8000;
    public const uint CmdShowSettings = WmApp + 1;
    public const uint CmdReloadConfig = WmApp + 2;
    public const uint CmdAdvanceNow = WmApp + 3; // wParam = 0xFFFF for all monitors, or 0..N for monitor index
    public const uint CmdTogglePause = WmApp + 4;
    public const uint CmdSetPause = WmApp + 5; // wParam = 1 (paused) or 0 (running)
    public const uint CmdGetState = WmApp + 6; // returns bitmask via SendMessageTimeoutW
    public const uint CmdExit = WmApp + 7;
    public const uint CmdRegisterUiHwnd = WmApp + 8; // wParam = UI window HWND (or IntPtr.Zero to unregister)
    public const uint MsgStateChanged = WmApp + 20;  // daemon -> UI instant state/wallpaper change push

    public const int AllMonitorsParam = 0xFFFF;

    // Bitmask layout for CmdGetState result
    public const int StateFlagValid = 1 << 0;
    public const int StateFlagPaused = 1 << 1;
    public const int StateFlagFullscreenWaiting = 1 << 2;
    public const int StateSlideshowCountShift = 8;

    public static IntPtr EncodeState(bool isPaused, bool isWaitingForFullscreenExit, int activeSlideshowCount)
    {
        int value = StateFlagValid;
        if (isPaused)
        {
            value |= StateFlagPaused;
        }

        if (isWaitingForFullscreenExit)
        {
            value |= StateFlagFullscreenWaiting;
        }

        value |= Math.Clamp(activeSlideshowCount, 0, 255) << StateSlideshowCountShift;
        return new IntPtr(value);
    }

    public static DaemonState DecodeState(IntPtr raw)
    {
        int v = unchecked((int)raw.ToInt64());
        if ((v & StateFlagValid) == 0)
        {
            return new DaemonState(false, false, false, 0);
        }

        return new DaemonState(
            IsRunning: true,
            IsPaused: (v & StateFlagPaused) != 0,
            IsWaitingForFullscreenExit: (v & StateFlagFullscreenWaiting) != 0,
            ActiveSlideshowCount: (v >> StateSlideshowCountShift) & 0xFF);
    }

    public static IntPtr FindDaemonWindow()
        => NativeMethods.FindWindowW(DaemonWindowClassName, null);

    public static bool IsDaemonRunning()
        => FindDaemonWindow() != IntPtr.Zero;

    public static bool SendCommand(uint cmd, IntPtr wParam = default, IntPtr lParam = default)
    {
        var hwnd = FindDaemonWindow();
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        return NativeMethods.PostMessageW(hwnd, cmd, wParam, lParam);
    }

    public static DaemonState QueryState(uint timeoutMs = 400)
    {
        var hwnd = FindDaemonWindow();
        if (hwnd == IntPtr.Zero)
        {
            return new DaemonState(false, false, false, 0);
        }

        var ok = NativeMethods.SendMessageTimeoutW(
            hwnd,
            CmdGetState,
            IntPtr.Zero,
            IntPtr.Zero,
            NativeMethods.SMTO_ABORTIFHUNG,
            timeoutMs,
            out var result);

        return ok == IntPtr.Zero
            ? new DaemonState(false, false, false, 0)
            : DecodeState(result);
    }
}
