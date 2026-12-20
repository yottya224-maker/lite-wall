using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using LiteWall.Interop;
using LiteWall.Models;
using LiteWall.Services;

namespace LiteWall;

internal sealed class DaemonHost : IDisposable
{
    private const uint WmDestroy = 0x0002;
    private const uint WmClose = 0x0010;
    private const uint WmDisplayChange = 0x007E;
    private const uint WmTimer = 0x0113;
    private const uint WmPowerBroadcast = 0x0218;
    private const uint WmUser = 0x0400;
    private const uint WmTrayCallback = WmUser + 100;

    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmContextMenu = 0x007B;

    private const int PbtApmResumeAutomatic = 0x0012;
    private const int PbtApmResumeSuspend = 0x0007;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const uint MfString = 0x00000000;
    private const uint MfGrayed = 0x00000001;
    private const uint MfSeparator = 0x00000800;
    private const uint TpmRightButton = 0x0002;
    private const uint TpmReturnCmd = 0x0100;
    private const uint TpmNonotify = 0x0080;

    private const uint MenuOpenSettings = 1001;
    private const uint MenuNextWallpaper = 1002;
    private const uint MenuTogglePause = 1003;
    private const uint MenuExit = 1004;

    private static readonly IntPtr TimerSlideshow = new(1);
    private static readonly IntPtr TimerDebounce = new(2);
    private const uint FullscreenRecheckIntervalMs = 5000;
    private const uint TopologyDebounceMs = 1500;

    private const uint ImageIcon = 1;
    private const uint LrDefaultColor = 0x00000000;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public Point pt;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassEx lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetTimer(IntPtr hWnd, IntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool KillTimer(IntPtr hWnd, IntPtr uIDEvent);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool SetMenuDefaultItem(IntPtr hMenu, uint uItem, uint fByPos);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hWnd, IntPtr lptpm);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconIndirect(ref IconInfo piconinfo);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, byte[] lpBits);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        string lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfo lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public uint cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public uint dwX;
        public uint dwY;
        public uint dwXSize;
        public uint dwYSize;
        public uint dwXCountChars;
        public uint dwYCountChars;
        public uint dwFillAttribute;
        public uint dwFlags;
        public ushort wShowWindow;
        public ushort cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    private const uint CreateNoWindow = 0x08000000;
    private const uint StartfUseShowWindow = 0x00000001;
    private const ushort SwShowNormal = 1;
    private const ushort SwHide = 0;

    [DllImport("imm32.dll")]
    private static extern bool ImmDisableIME(uint idThread);

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr LoadImageW(
        IntPtr hInst,
        IntPtr lpszName,
        uint uType,
        int cxDesired,
        int cyDesired,
        uint fuLoad);

    private sealed class MonitorRuntimeState
    {
        public ImageDeck Deck { get; } = new();
        public long NextSwitchTickMs { get; set; } = long.MaxValue;
        public string? LastAppliedOriginalImage { get; set; }
    }

    private readonly WallpaperService _wallpaperService = new(releaseAfterUse: true, useDisposableStaThread: true);
    private readonly Dictionary<string, MonitorRuntimeState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly WndProcDelegate _wndProcDelegate;

    private AppConfig _config = new();
    private IntPtr _hwnd;
    private IntPtr _uiHwnd;
    private IntPtr _activeIcon;
    private IntPtr _pausedIcon;
    private uint _taskbarCreatedMsg;
    private bool _isPaused;
    private bool _isWaitingForFullscreenExit;
    private bool _disposed;
    private bool _trayAdded;
    private bool _cacheWarmTriggered;

    public DaemonHost()
    {
        _wndProcDelegate = WndProc;
    }

    public int Run(bool openUiOnStart)
    {
        try
        {
            // Prevent unnecessary IME / MSCTF.dll (~1.4MB) loading on the hidden tray window
            _ = ImmDisableIME(0);
        }
        catch
        {
            // Non-fatal
        }

        _taskbarCreatedMsg = NativeMethods.RegisterWindowMessageW("TaskbarCreated");

        var hInstance = GetModuleHandleW(null);
        var wcx = new WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
            lpfnWndProc = _wndProcDelegate,
            hInstance = hInstance,
            lpszClassName = IpcProtocol.DaemonWindowClassName
        };

        RegisterClassExW(ref wcx);

        _hwnd = CreateWindowExW(
            dwExStyle: 0,
            lpClassName: IpcProtocol.DaemonWindowClassName,
            lpWindowName: "LiteWall",
            dwStyle: 0,
            x: 0,
            y: 0,
            nWidth: 0,
            nHeight: 0,
            hWndParent: IntPtr.Zero,
            hMenu: IntPtr.Zero,
            hInstance: hInstance,
            lpParam: IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            return 1;
        }

        _activeIcon = LoadRawEmbeddedIcon("LiteWall.Active16.bin") ?? LoadDefaultAppIcon();
        _pausedIcon = LoadRawEmbeddedIcon("LiteWall.Paused16.bin") ?? _activeIcon;

        AddOrUpdateTrayIcon(add: true);

        _config = DaemonConfigReader.Load();
        ApplyConfig(_config, applyImmediately: true);

        if (openUiOnStart)
        {
            LaunchSettingsUi();
        }
        else
        {
            MaybeTriggerBackgroundCacheWarm();
        }

        TrimMemoryAggressive();

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        RemoveTrayIcon();
        return 0;
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == _taskbarCreatedMsg && _taskbarCreatedMsg != 0)
            {
                AddOrUpdateTrayIcon(add: true);
                return IntPtr.Zero;
            }

            switch (msg)
            {
                case WmTrayCallback:
                    HandleTrayCallback((uint)(lParam.ToInt64() & 0xFFFF));
                    return IntPtr.Zero;

                case WmTimer:
                    if (wParam == TimerSlideshow)
                    {
                        OnSlideshowTimerTick();
                    }
                    else if (wParam == TimerDebounce)
                    {
                        KillTimer(_hwnd, TimerDebounce);
                        ApplyConfig(_config, applyImmediately: false);
                        TrimMemoryAggressive();
                    }
                    return IntPtr.Zero;

                case WmDisplayChange:
                    ScheduleTopologyRefresh();
                    return IntPtr.Zero;

                case WmPowerBroadcast:
                    int evt = wParam.ToInt32();
                    if (evt is PbtApmResumeAutomatic or PbtApmResumeSuspend)
                    {
                        ScheduleTopologyRefresh();
                    }
                    return IntPtr.Zero;

                case IpcProtocol.CmdShowSettings:
                    LaunchSettingsUi();
                    return IntPtr.Zero;

                case IpcProtocol.CmdReloadConfig:
                    _config = DaemonConfigReader.Load();
                    _cacheWarmTriggered = false;
                    ApplyConfig(_config, applyImmediately: true);
                    TrimMemoryAggressive();
                    return IntPtr.Zero;

                case IpcProtocol.CmdAdvanceNow:
                    HandleAdvanceNowIpc(wParam.ToInt32());
                    TrimMemoryAggressive();
                    return IntPtr.Zero;

                case IpcProtocol.CmdTogglePause:
                    SetPaused(!_isPaused);
                    return IntPtr.Zero;

                case IpcProtocol.CmdSetPause:
                    SetPaused(wParam != IntPtr.Zero);
                    return IntPtr.Zero;

                case IpcProtocol.CmdGetState:
                    return IpcProtocol.EncodeState(_isPaused, _isWaitingForFullscreenExit, GetActiveSlideshowCount());

                case IpcProtocol.CmdRegisterUiHwnd:
                    _uiHwnd = wParam;
                    return IntPtr.Zero;

                case IpcProtocol.CmdExit:
                case WmClose:
                    DestroyWindow(_hwnd);
                    return IntPtr.Zero;

                case WmDestroy:
                    KillTimer(_hwnd, TimerSlideshow);
                    KillTimer(_hwnd, TimerDebounce);
                    PostQuitMessage(0);
                    return IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            ConfigService.LogError("DaemonHost.WndProc", ex);
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void HandleTrayCallback(uint eventId)
    {
        if (eventId == WmLButtonUp)
        {
            LaunchSettingsUi();
        }
        else if (eventId is WmRButtonUp or WmContextMenu)
        {
            ShowTrayContextMenu();
        }
    }

    private void ShowTrayContextMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            AppendMenuW(menu, MfString, new UIntPtr(MenuOpenSettings), "設定を開く...");
            SetMenuDefaultItem(menu, MenuOpenSettings, 0);

            bool hasSlideshow = GetActiveSlideshowCount() > 0;
            AppendMenuW(menu, hasSlideshow ? MfString : (MfString | MfGrayed), new UIntPtr(MenuNextWallpaper), "今すぐ次の画像へ");
            AppendMenuW(menu, MfString, new UIntPtr(MenuTogglePause), _isPaused ? "再開" : "一時停止");
            AppendMenuW(menu, MfSeparator, UIntPtr.Zero, null);
            AppendMenuW(menu, MfString, new UIntPtr(MenuExit), "終了");

            GetCursorPos(out var pt);
            SetForegroundWindow(_hwnd);
            uint cmd = TrackPopupMenuEx(menu, TpmRightButton | TpmReturnCmd | TpmNonotify, pt.X, pt.Y, _hwnd, IntPtr.Zero);
            NativeMethods.PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);

            switch (cmd)
            {
                case MenuOpenSettings:
                    LaunchSettingsUi();
                    break;
                case MenuNextWallpaper:
                    AdvanceNow(null);
                    TrimMemoryAggressive();
                    break;
                case MenuTogglePause:
                    SetPaused(!_isPaused);
                    break;
                case MenuExit:
                    DestroyWindow(_hwnd);
                    break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private void AddOrUpdateTrayIcon(bool add)
    {
        string tip = _isPaused
            ? "LiteWall - 一時停止中"
            : _isWaitingForFullscreenExit
                ? "LiteWall - フルスクリーン待機中"
                : "LiteWall - 稼働中";

        var nid = new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = WmTrayCallback,
            hIcon = _isPaused ? _pausedIcon : _activeIcon,
            szTip = tip
        };

        if (add || !_trayAdded)
        {
            _trayAdded = Shell_NotifyIconW(NimAdd, ref nid);
        }
        else
        {
            Shell_NotifyIconW(NimModify, ref nid);
        }
    }

    private void RemoveTrayIcon()
    {
        if (!_trayAdded)
        {
            return;
        }

        var nid = new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _hwnd,
            uID = 1
        };
        Shell_NotifyIconW(NimDelete, ref nid);
        _trayAdded = false;
    }

    private void ApplyConfig(AppConfig config, bool applyImmediately)
    {
        var monitors = SafeGetConnectedMonitors();

        bool hasManaged = false;
        foreach (var m in monitors)
        {
            if (config.Monitors.TryGetValue(m.DevicePath, out var mc) &&
                mc.Mode is MonitorMode.Static or MonitorMode.Slideshow)
            {
                hasManaged = true;
                break;
            }
        }

        if (hasManaged)
        {
            try
            {
                _wallpaperService.SetPosition(config.Position);
            }
            catch
            {
                // Ignore transient shell error
            }
        }

        long now = Environment.TickCount64;

        foreach (var monitor in monitors)
        {
            if (!config.Monitors.TryGetValue(monitor.DevicePath, out var mc))
            {
                _states.Remove(monitor.DevicePath);
                continue;
            }

            if (!_states.TryGetValue(monitor.DevicePath, out var state))
            {
                state = new MonitorRuntimeState();
                _states[monitor.DevicePath] = state;
            }

            switch (mc.Mode)
            {
                case MonitorMode.None:
                    state.NextSwitchTickMs = long.MaxValue;
                    break;

                case MonitorMode.Static:
                    state.NextSwitchTickMs = long.MaxValue;
                    if (!string.IsNullOrWhiteSpace(mc.StaticImagePath) && File.Exists(mc.StaticImagePath))
                    {
                        int tw = Math.Clamp(monitor.Bounds.Width, 640, WallpaperCacheIndex.DefaultMaxWidth);
                        int th = Math.Clamp(monitor.Bounds.Height, 360, WallpaperCacheIndex.DefaultMaxHeight);
                        var expectedCache = WallpaperCacheIndex.BuildCacheFilePath(mc.StaticImagePath, tw, th);
                        bool matchesStatic = string.Equals(monitor.CurrentWallpaper, mc.StaticImagePath, StringComparison.OrdinalIgnoreCase) ||
                                             (expectedCache != null && string.Equals(monitor.CurrentWallpaper, expectedCache, StringComparison.OrdinalIgnoreCase));
                        if (!matchesStatic)
                        {
                            TrySetWallpaperOptimized(monitor, mc.StaticImagePath!, state);
                        }
                        else
                        {
                            state.LastAppliedOriginalImage = mc.StaticImagePath;
                        }
                    }
                    break;

                case MonitorMode.Slideshow:
                    var slideImages = config.GetEffectiveSlideshowImages(mc);
                    state.Deck.Configure(slideImages, mc.GetEffectiveOrder(), state.LastAppliedOriginalImage ?? monitor.CurrentWallpaper);

                    bool currentInList = false;
                    if (!string.IsNullOrWhiteSpace(monitor.CurrentWallpaper))
                    {
                        int tw = Math.Clamp(monitor.Bounds.Width, 640, WallpaperCacheIndex.DefaultMaxWidth);
                        int th = Math.Clamp(monitor.Bounds.Height, 360, WallpaperCacheIndex.DefaultMaxHeight);
                        foreach (var p in slideImages)
                        {
                            if (string.Equals(p, monitor.CurrentWallpaper, StringComparison.OrdinalIgnoreCase))
                            {
                                currentInList = true;
                                break;
                            }
                            var cached = WallpaperCacheIndex.BuildCacheFilePath(p, tw, th);
                            if (cached != null && string.Equals(cached, monitor.CurrentWallpaper, StringComparison.OrdinalIgnoreCase))
                            {
                                currentInList = true;
                                break;
                            }
                        }
                    }

                    if (applyImmediately && (!currentInList || state.LastAppliedOriginalImage == null))
                    {
                        if (!(config.PauseOnFullscreen && NativeMethods.IsFullscreenOrLocked()))
                        {
                            var first = state.Deck.Next();
                            if (first != null)
                            {
                                TrySetWallpaperOptimized(monitor, first, state);
                            }
                        }
                    }

                    state.NextSwitchTickMs = now + (mc.GetClampedIntervalSeconds() * 1000L);
                    break;
            }
        }

        _isWaitingForFullscreenExit = false;
        RescheduleTimer();
        AddOrUpdateTrayIcon(add: false);
        NotifyUiStateChanged();
    }

    private void NotifyUiStateChanged()
    {
        if (_uiHwnd == IntPtr.Zero)
        {
            return;
        }

        if (!NativeMethods.PostMessageW(_uiHwnd, IpcProtocol.MsgStateChanged, IntPtr.Zero, IntPtr.Zero))
        {
            // UI window no longer exists
            _uiHwnd = IntPtr.Zero;
        }
    }

    private void HandleAdvanceNowIpc(int monitorIndexParam)
    {
        if (monitorIndexParam == IpcProtocol.AllMonitorsParam || monitorIndexParam < 0)
        {
            AdvanceNow(null);
            return;
        }

        var monitors = SafeGetConnectedMonitors();
        if (monitorIndexParam < monitors.Count)
        {
            AdvanceNow(monitors[monitorIndexParam].DevicePath);
        }
        else
        {
            AdvanceNow(null);
        }
    }

    private void AdvanceNow(string? specificDevicePath)
    {
        var monitors = SafeGetConnectedMonitors();
        long now = Environment.TickCount64;
        bool advanced = false;

        foreach (var monitor in monitors)
        {
            if (specificDevicePath != null &&
                !string.Equals(monitor.DevicePath, specificDevicePath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!_config.Monitors.TryGetValue(monitor.DevicePath, out var mc) ||
                mc.Mode != MonitorMode.Slideshow)
            {
                continue;
            }

            if (!_states.TryGetValue(monitor.DevicePath, out var state))
            {
                state = new MonitorRuntimeState();
                _states[monitor.DevicePath] = state;
            }

            var slideImages = _config.GetEffectiveSlideshowImages(mc);
            state.Deck.Configure(slideImages, mc.GetEffectiveOrder(), state.LastAppliedOriginalImage ?? monitor.CurrentWallpaper);
            var next = state.Deck.Next();
            if (next != null)
            {
                TrySetWallpaperOptimized(monitor, next, state);
                state.NextSwitchTickMs = now + (mc.GetClampedIntervalSeconds() * 1000L);
                advanced = true;
            }
        }

        if (advanced)
        {
            _isWaitingForFullscreenExit = false;
            RescheduleTimer();
            AddOrUpdateTrayIcon(add: false);
            NotifyUiStateChanged();
        }
    }

    private void SetPaused(bool paused)
    {
        if (_isPaused == paused)
        {
            return;
        }

        _isPaused = paused;
        if (_isPaused)
        {
            KillTimer(_hwnd, TimerSlideshow);
            _isWaitingForFullscreenExit = false;
        }
        else
        {
            long now = Environment.TickCount64;
            foreach (var kv in _states)
            {
                if (_config.Monitors.TryGetValue(kv.Key, out var mc) && mc.Mode == MonitorMode.Slideshow)
                {
                    if (kv.Value.NextSwitchTickMs <= now)
                    {
                        kv.Value.NextSwitchTickMs = now + (mc.GetClampedIntervalSeconds() * 1000L);
                    }
                }
            }

            RescheduleTimer();
        }

        AddOrUpdateTrayIcon(add: false);
        NotifyUiStateChanged();
    }

    private void OnSlideshowTimerTick()
    {
        KillTimer(_hwnd, TimerSlideshow);
        if (_disposed || _isPaused)
        {
            return;
        }

        if (_config.PauseOnFullscreen && NativeMethods.IsFullscreenOrLocked())
        {
            if (!_isWaitingForFullscreenExit)
            {
                _isWaitingForFullscreenExit = true;
                AddOrUpdateTrayIcon(add: false);
                NotifyUiStateChanged();
            }

            SetTimer(_hwnd, TimerSlideshow, FullscreenRecheckIntervalMs, IntPtr.Zero);
            return;
        }

        bool wasWaiting = _isWaitingForFullscreenExit;
        _isWaitingForFullscreenExit = false;

        long now = Environment.TickCount64;
        var monitors = SafeGetConnectedMonitors();
        bool changed = false;

        foreach (var monitor in monitors)
        {
            if (!_config.Monitors.TryGetValue(monitor.DevicePath, out var mc) ||
                mc.Mode != MonitorMode.Slideshow)
            {
                continue;
            }

            if (!_states.TryGetValue(monitor.DevicePath, out var state))
            {
                state = new MonitorRuntimeState { NextSwitchTickMs = now };
                _states[monitor.DevicePath] = state;
            }

            if (state.NextSwitchTickMs > now)
            {
                continue;
            }

            var slideImages = _config.GetEffectiveSlideshowImages(mc);
            state.Deck.Configure(slideImages, mc.GetEffectiveOrder(), state.LastAppliedOriginalImage ?? monitor.CurrentWallpaper);
            var next = state.Deck.Next();
            if (next != null)
            {
                TrySetWallpaperOptimized(monitor, next, state);
                changed = true;
            }

            state.NextSwitchTickMs = now + (mc.GetClampedIntervalSeconds() * 1000L);
        }

        RescheduleTimer();
        if (changed || wasWaiting)
        {
            AddOrUpdateTrayIcon(add: false);
            NotifyUiStateChanged();
        }

        if (changed)
        {
            TrimMemoryAggressive();
        }
    }

    private void RescheduleTimer()
    {
        KillTimer(_hwnd, TimerSlideshow);
        if (_disposed || _isPaused)
        {
            return;
        }

        long now = Environment.TickCount64;
        long earliest = long.MaxValue;

        foreach (var kv in _states)
        {
            if (!_config.Monitors.TryGetValue(kv.Key, out var mc) ||
                mc.Mode != MonitorMode.Slideshow ||
                _config.GetEffectiveSlideshowImages(mc).Count == 0)
            {
                continue;
            }

            if (kv.Value.NextSwitchTickMs == long.MaxValue)
            {
                kv.Value.NextSwitchTickMs = now + (mc.GetClampedIntervalSeconds() * 1000L);
            }

            if (kv.Value.NextSwitchTickMs < earliest)
            {
                earliest = kv.Value.NextSwitchTickMs;
            }
        }

        if (earliest == long.MaxValue)
        {
            return;
        }

        long delay = Math.Clamp(earliest - now, 250L, 86_400_000L);
        SetTimer(_hwnd, TimerSlideshow, (uint)delay, IntPtr.Zero);
    }

    private void ScheduleTopologyRefresh()
    {
        KillTimer(_hwnd, TimerDebounce);
        SetTimer(_hwnd, TimerDebounce, TopologyDebounceMs, IntPtr.Zero);
    }

    private void TrySetWallpaperOptimized(MonitorInfo monitor, string originalImagePath, MonitorRuntimeState state)
    {
        try
        {
            int tw = Math.Clamp(monitor.Bounds.Width, 640, WallpaperCacheIndex.DefaultMaxWidth);
            int th = Math.Clamp(monitor.Bounds.Height, 360, WallpaperCacheIndex.DefaultMaxHeight);
            var targetPath = WallpaperCacheIndex.ResolveForApply(originalImagePath, tw, th, out bool usedCache);

            if (!usedCache)
            {
                MaybeTriggerBackgroundCacheWarm();
            }

            if (_wallpaperService.SetWallpaper(monitor.DevicePath, targetPath))
            {
                state.LastAppliedOriginalImage = originalImagePath;
            }
        }
        catch
        {
            // Swallow transient shell errors; next timer tick will retry
        }
    }

    private int GetActiveSlideshowCount()
    {
        var monitors = SafeGetConnectedMonitors();
        int count = 0;
        foreach (var m in monitors)
        {
            if (_config.Monitors.TryGetValue(m.DevicePath, out var mc) &&
                mc.Mode == MonitorMode.Slideshow &&
                _config.GetEffectiveSlideshowImages(mc).Count > 0)
            {
                count++;
            }
        }
        return count;
    }

    private List<MonitorInfo> SafeGetConnectedMonitors()
    {
        try
        {
            return _wallpaperService.GetConnectedMonitors(includeFriendlyNames: false, resolveOriginalPath: false);
        }
        catch
        {
            return new List<MonitorInfo>();
        }
    }

    private void LaunchSettingsUi()
    {
        try
        {
            var uiExe = ConfigService.UiExePath;
            if (!File.Exists(uiExe))
            {
                return;
            }

            StartProcessDirect(uiExe, null, hidden: false);
        }
        catch (Exception ex)
        {
            ConfigService.LogError("DaemonHost.LaunchSettingsUi", ex);
        }
    }

    private void MaybeTriggerBackgroundCacheWarm()
    {
        if (_cacheWarmTriggered)
        {
            return;
        }

        try
        {
            var monitors = SafeGetConnectedMonitors();
            if (!WallpaperCacheIndex.HasAnyMissingCache(_config, monitors))
            {
                return;
            }

            var uiExe = ConfigService.UiExePath;
            if (!File.Exists(uiExe))
            {
                return;
            }

            _cacheWarmTriggered = true;
            StartProcessDirect(uiExe, "--warm-cache", hidden: true);
        }
        catch (Exception ex)
        {
            ConfigService.LogError("DaemonHost.MaybeTriggerBackgroundCacheWarm", ex);
        }
    }

    private static bool StartProcessDirect(string exePath, string? args, bool hidden)
    {
        var cmdLine = string.IsNullOrEmpty(args) ? $"\"{exePath}\"" : $"\"{exePath}\" {args}";
        var si = new StartupInfo
        {
            cb = (uint)Marshal.SizeOf<StartupInfo>(),
            dwFlags = StartfUseShowWindow,
            wShowWindow = hidden ? SwHide : SwShowNormal
        };
        uint flags = hidden ? CreateNoWindow : 0u;
        bool ok = CreateProcessW(
            exePath,
            cmdLine,
            IntPtr.Zero,
            IntPtr.Zero,
            false,
            flags,
            IntPtr.Zero,
            AppContext.BaseDirectory,
            ref si,
            out var pi);
        if (ok)
        {
            if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
        }
        return ok;
    }

    private static void TrimMemoryAggressive()
    {
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        NativeMethods.TrimWorkingSet();
    }

    // Loads raw 32-bit BGRA icon frame directly via GDI CreateBitmap (zero WIC/WindowsCodecs.dll overhead)
    private static IntPtr? LoadRawEmbeddedIcon(string resourceName)
    {
        IntPtr hbmColor = IntPtr.Zero;
        IntPtr hbmMask = IntPtr.Zero;
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream(resourceName);
            if (stream == null)
            {
                return null;
            }

            using var br = new BinaryReader(stream);
            int width = br.ReadInt32();
            int height = br.ReadInt32();
            int expected = width * height * 4;
            var pixels = br.ReadBytes(expected);
            if (width <= 0 || height <= 0 || pixels.Length != expected)
            {
                return null;
            }

            hbmColor = CreateBitmap(width, height, 1, 32, pixels);
            if (hbmColor == IntPtr.Zero)
            {
                return null;
            }

            int maskStride = ((width + 15) / 16) * 2;
            var maskBits = new byte[maskStride * height];
            hbmMask = CreateBitmap(width, height, 1, 1, maskBits);
            if (hbmMask == IntPtr.Zero)
            {
                return null;
            }

            var info = new IconInfo
            {
                fIcon = true,
                hbmMask = hbmMask,
                hbmColor = hbmColor
            };

            var hIcon = CreateIconIndirect(ref info);
            return hIcon != IntPtr.Zero ? hIcon : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hbmMask != IntPtr.Zero) DeleteObject(hbmMask);
            if (hbmColor != IntPtr.Zero) DeleteObject(hbmColor);
        }
    }

    private static IntPtr LoadDefaultAppIcon()
    {
        return LoadImageW(IntPtr.Zero, new IntPtr(32512), ImageIcon, 16, 16, 0x00008000);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        RemoveTrayIcon();
        _wallpaperService.Dispose();

        if (_pausedIcon != IntPtr.Zero && _pausedIcon != _activeIcon)
        {
            NativeMethods.DestroyIcon(_pausedIcon);
            _pausedIcon = IntPtr.Zero;
        }

        if (_activeIcon != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_activeIcon);
            _activeIcon = IntPtr.Zero;
        }
    }
}
