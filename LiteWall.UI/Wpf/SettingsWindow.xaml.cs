using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiteWall.Interop;
using LiteWall.Models;
using LiteWall.Services;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;

namespace LiteWall.UI.Wpf;

public partial class SettingsWindow : Window
{
    private const int CardDecodeWidth = 220;
    private const string ReorderDataFormat = "LiteWall.ImageReorderPath";

    private static readonly (DesktopWallpaperPosition Position, string Label)[] PositionItems =
    {
        (DesktopWallpaperPosition.Fill, "画面に合わせる (Fill)"),
        (DesktopWallpaperPosition.Fit, "画面に収める (Fit)"),
        (DesktopWallpaperPosition.Stretch, "拡大して表示 (Stretch)"),
        (DesktopWallpaperPosition.Center, "中央に表示 (Center)"),
        (DesktopWallpaperPosition.Tile, "並べて表示 (Tile)"),
        (DesktopWallpaperPosition.Span, "スパン (Span)")
    };

    private static readonly SolidColorBrush SelectedCardBg = Freeze(new SolidColorBrush(WpfColor.FromRgb(27, 32, 52)));
    private static readonly SolidColorBrush NormalCardBg = Freeze(new SolidColorBrush(WpfColor.FromRgb(21, 24, 34)));
    private static readonly SolidColorBrush SelectedCardBorder = Freeze(new SolidColorBrush(WpfColor.FromRgb(99, 102, 241)));
    private static readonly SolidColorBrush NormalCardBorder = Freeze(new SolidColorBrush(WpfColor.FromRgb(37, 42, 56)));
    private static readonly SolidColorBrush PrimaryRoleBg = Freeze(new SolidColorBrush(WpfColor.FromRgb(38, 35, 79)));
    private static readonly SolidColorBrush PrimaryRoleFg = Freeze(new SolidColorBrush(WpfColor.FromRgb(165, 180, 252)));
    private static readonly SolidColorBrush SubRoleBg = Freeze(new SolidColorBrush(WpfColor.FromRgb(17, 42, 58)));
    private static readonly SolidColorBrush SubRoleFg = Freeze(new SolidColorBrush(WpfColor.FromRgb(125, 211, 252)));
    private static readonly SolidColorBrush ModeNoneBg = Freeze(new SolidColorBrush(WpfColor.FromRgb(28, 32, 46)));
    private static readonly SolidColorBrush ModeNoneBorder = Freeze(new SolidColorBrush(WpfColor.FromRgb(51, 58, 79)));
    private static readonly SolidColorBrush ModeNoneFg = Freeze(new SolidColorBrush(WpfColor.FromRgb(148, 163, 184)));
    private static readonly SolidColorBrush ModeStaticBg = Freeze(new SolidColorBrush(WpfColor.FromRgb(14, 44, 36)));
    private static readonly SolidColorBrush ModeStaticBorder = Freeze(new SolidColorBrush(WpfColor.FromRgb(16, 185, 129)));
    private static readonly SolidColorBrush ModeStaticFg = Freeze(new SolidColorBrush(WpfColor.FromRgb(110, 231, 183)));
    private static readonly SolidColorBrush ModeSlideBg = Freeze(new SolidColorBrush(WpfColor.FromRgb(31, 32, 72)));
    private static readonly SolidColorBrush ModeSlideBorder = Freeze(new SolidColorBrush(WpfColor.FromRgb(99, 102, 241)));
    private static readonly SolidColorBrush ModeSlideFg = Freeze(new SolidColorBrush(WpfColor.FromRgb(199, 210, 254)));
    private static readonly SolidColorBrush ActiveThumbBorder = Freeze(new SolidColorBrush(WpfColor.FromRgb(16, 185, 129)));
    private static readonly SolidColorBrush DropTargetThumbBorder = Freeze(new SolidColorBrush(WpfColor.FromRgb(129, 140, 248)));
    private static readonly SolidColorBrush NormalThumbBorder = Freeze(new SolidColorBrush(WpfColor.FromRgb(42, 48, 66)));

    private sealed class MonitorCardVm : INotifyPropertyChanged
    {
        private BitmapSource? _thumbnail;
        public required MonitorInfo Info { get; init; }
        public string DevicePath => Info.DevicePath;
        public int DisplayNumber => Info.DisplayNumber;
        public string ShortLabel => Info.ShortLabel;
        public string RoleBadge => Info.RoleBadge;
        public string Subtitle => Info.Subtitle;
        public WpfBrush RoleBadgeBackground => Info.IsPrimary ? PrimaryRoleBg : SubRoleBg;
        public WpfBrush RoleBadgeForeground => Info.IsPrimary ? PrimaryRoleFg : SubRoleFg;
        public WpfBrush NumberBadgeBrush => Info.IsPrimary ? SelectedCardBorder : SubRoleFg;
        public WpfBrush CardBackground { get; set; } = NormalCardBg;
        public WpfBrush CardBorderBrush { get; set; } = NormalCardBorder;
        public Thickness CardBorderThickness { get; set; } = new(1);
        public string ModeBadgeText { get; set; } = "管理しない";
        public WpfBrush ModeBadgeBackground { get; set; } = ModeNoneBg;
        public WpfBrush ModeBadgeBorder { get; set; } = ModeNoneBorder;
        public WpfBrush ModeBadgeForeground { get; set; } = ModeNoneFg;

        public BitmapSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EmptyThumbVisibility)));
            }
        }

        public Visibility EmptyThumbVisibility => _thumbnail == null ? Visibility.Visible : Visibility.Collapsed;

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class ImageCardVm : INotifyPropertyChanged
    {
        private BitmapSource? _thumbnail;
        private bool _isActive;
        private bool _isDropTarget;
        private int _orderNumber;
        private bool _showOrderControls;

        public required string FullPath { get; init; }
        public string FileName => Path.GetFileName(FullPath);

        public bool IsActive
        {
            get => _isActive;
            set
            {
                _isActive = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActiveBadgeVisibility)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CardBorderBrush)));
            }
        }

        public bool IsDropTarget
        {
            get => _isDropTarget;
            set
            {
                if (_isDropTarget != value)
                {
                    _isDropTarget = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CardBorderBrush)));
                }
            }
        }

        public int OrderNumber
        {
            get => _orderNumber;
            set
            {
                if (_orderNumber != value)
                {
                    _orderNumber = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OrderNumber)));
                }
            }
        }

        public bool ShowOrderControls
        {
            get => _showOrderControls;
            set
            {
                if (_showOrderControls != value)
                {
                    _showOrderControls = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OrderIndexVisibility)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReorderButtonsVisibility)));
                }
            }
        }

        public BitmapSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }

        public Visibility ActiveBadgeVisibility => _isActive ? Visibility.Visible : Visibility.Collapsed;
        public Visibility OrderIndexVisibility => _showOrderControls ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ReorderButtonsVisibility => _showOrderControls ? Visibility.Visible : Visibility.Collapsed;
        public WpfBrush CardBorderBrush => _isDropTarget
            ? DropTargetThumbBorder
            : _isActive
                ? ActiveThumbBorder
                : NormalThumbBorder;

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly WallpaperService? _wallpaperService;
    private readonly Action<AppConfig>? _onSaveAndApply;
    private readonly ObservableCollection<MonitorCardVm> _monitorCards = new();
    private readonly ObservableCollection<ImageCardVm> _imageCards = new();
    private readonly ObservableCollection<ImageCardVm> _staticSharedCards = new();
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3.0) };
    private readonly DispatcherTimer _intervalDebounceTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _statusPollTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly bool _isPreviewMode;

    private const int WmSettingChange = 0x001A;
    private const int SpiSetDeskWallpaper = 0x0014;

    private AppConfig _config;
    private List<MonitorInfo> _monitors = new();
    private string? _selectedDevicePath;
    private bool _suppressEvents;
    private bool _isPaused;
    private bool _isFullscreenWaiting;
    private CancellationTokenSource? _thumbLoadCts;
    private CancellationTokenSource? _staticLoadCts;
    private HwndSource? _hwndSource;
    private IntPtr _windowHwnd;
    private IntPtr _registeredDaemonHwnd;
    private bool _pendingUiRefresh;
    private readonly Dictionary<string, string?> _lastShownWallpapers = new(StringComparer.OrdinalIgnoreCase);

    // Drag-to-reorder state
    private WpfPoint _dragStartPoint;
    private string? _draggedCardPath;

    public SettingsWindow(
        WallpaperService? wallpaperService,
        AppConfig initialConfig,
        Action<AppConfig>? onSaveAndApply,
        List<MonitorInfo>? previewMonitors = null,
        bool isPreviewMode = false,
        int initialMonitorIndex = 0)
    {
        _wallpaperService = wallpaperService;
        _onSaveAndApply = onSaveAndApply;
        _isPreviewMode = isPreviewMode;
        _config = initialConfig.Clone();

        InitializeComponent();

        MonitorCardsControl.ItemsSource = _monitorCards;
        SlideshowImagesControl.ItemsSource = _imageCards;
        StaticSharedImagesControl.ItemsSource = _staticSharedCards;

        foreach (var item in PositionItems)
        {
            PositionCombo.Items.Add(item.Label);
        }

        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastText.Text = string.Empty;
        };

        _intervalDebounceTimer.Tick += (_, _) =>
        {
            _intervalDebounceTimer.Stop();
            CommitIntervalInputAndSave();
        };

        _statusPollTimer.Tick += (_, _) =>
        {
            if (IsVisible && !_isPreviewMode)
            {
                EnsureUiRegisteredWithDaemon();
                ApplyControllerStatus();
                RefreshMonitorMetadataOnly(onlyIfChanged: true);
            }
        };

        LoadTrueColorIcons();
        LoadGlobalSettingsToUi();

        if (previewMonitors != null)
        {
            UpdateAlertBanners();
            if (initialMonitorIndex >= 0 && initialMonitorIndex < previewMonitors.Count)
            {
                _selectedDevicePath = previewMonitors[initialMonitorIndex].DevicePath;
            }
            ApplyMonitorList(previewMonitors, syncThumbnails: true);
        }
        else
        {
            // Defer heavier I/O & process enumeration until after the window frame is shown
            Loaded += OnFirstLoaded;
        }

        if (!_isPreviewMode)
        {
            _statusPollTimer.Start();
        }
    }

    private void OnFirstLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstLoaded;

        _ = Task.Run(() =>
        {
            bool weRunning = ConfigService.IsWallpaperEngineRunning();
            bool autoAccent = ConfigService.IsWindowsAutoAccentColorEnabled();
            Dispatcher.BeginInvoke(() =>
            {
                WallpaperEngineBanner.Visibility = weRunning ? Visibility.Visible : Visibility.Collapsed;
                AccentColorBanner.Visibility = autoAccent ? Visibility.Visible : Visibility.Collapsed;
            }, DispatcherPriority.Background);
        });

        Dispatcher.BeginInvoke(() =>
        {
            RefreshMonitors();
            ApplyControllerStatus();
        }, DispatcherPriority.Loaded);

        _ = Task.Run(async () =>
        {
            await Task.Delay(2000).ConfigureAwait(false);
            WicThumbnailLoader.PruneDiskCacheAsync();
        });
    }

    private void LoadTrueColorIcons()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();

            using (var icoStream = asm.GetManifestResourceStream("LiteWall.App.ico"))
            {
                if (icoStream != null)
                {
                    var icoFrame = BitmapFrame.Create(icoStream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    icoFrame.Freeze();
                    Icon = icoFrame;
                }
            }

            using (var brandStream = asm.GetManifestResourceStream("LiteWall.Brand64.png"))
            {
                if (brandStream != null)
                {
                    var brandFrame = BitmapFrame.Create(brandStream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    brandFrame.Freeze();
                    HeaderBrandIcon.Source = brandFrame;
                }
            }
        }
        catch (Exception ex)
        {
            ConfigService.LogError("SettingsWindow.LoadTrueColorIcons", ex);
        }
    }

    public void RefreshLiveState()
    {
        UpdateAlertBanners();
        ApplyControllerStatus();
        RefreshMonitorMetadataOnly();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _windowHwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.EnableDarkTitleBar(_windowHwnd);

        if (!_isPreviewMode && _windowHwnd != IntPtr.Zero)
        {
            _hwndSource = HwndSource.FromHwnd(_windowHwnd);
            _hwndSource?.AddHook(WndProcHook);
            EnsureUiRegisteredWithDaemon();
        }
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == (int)IpcProtocol.MsgStateChanged ||
            (msg == WmSettingChange && wParam.ToInt64() == SpiSetDeskWallpaper))
        {
            ScheduleLiveRefresh();
        }

        return IntPtr.Zero;
    }

    private void EnsureUiRegisteredWithDaemon()
    {
        if (_isPreviewMode || _windowHwnd == IntPtr.Zero)
        {
            return;
        }

        var daemonHwnd = IpcProtocol.FindDaemonWindow();
        if (daemonHwnd == IntPtr.Zero)
        {
            _registeredDaemonHwnd = IntPtr.Zero;
            return;
        }

        if (daemonHwnd != _registeredDaemonHwnd)
        {
            if (NativeMethods.PostMessageW(daemonHwnd, IpcProtocol.CmdRegisterUiHwnd, _windowHwnd, IntPtr.Zero))
            {
                _registeredDaemonHwnd = daemonHwnd;
            }
        }
    }

    private void ScheduleLiveRefresh()
    {
        if (_pendingUiRefresh || _isPreviewMode)
        {
            return;
        }

        _pendingUiRefresh = true;
        Dispatcher.BeginInvoke(() =>
        {
            _pendingUiRefresh = false;
            if (!IsLoaded || !IsVisible)
            {
                return;
            }

            ApplyControllerStatus();
            RefreshMonitorMetadataOnly();
        }, DispatcherPriority.Render);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!_isPreviewMode && _registeredDaemonHwnd != IntPtr.Zero)
        {
            NativeMethods.PostMessageW(_registeredDaemonHwnd, IpcProtocol.CmdRegisterUiHwnd, IntPtr.Zero, IntPtr.Zero);
            _registeredDaemonHwnd = IntPtr.Zero;
        }

        if (_hwndSource != null)
        {
            _hwndSource.RemoveHook(WndProcHook);
            _hwndSource = null;
        }

        _statusPollTimer.Stop();
        _toastTimer.Stop();
        _intervalDebounceTimer.Stop();
        _thumbLoadCts?.Cancel();
        _thumbLoadCts?.Dispose();
        _staticLoadCts?.Cancel();
        _staticLoadCts?.Dispose();
        base.OnClosed(e);
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    private void UpdateAlertBanners()
    {
        WallpaperEngineBanner.Visibility = ConfigService.IsWallpaperEngineRunning()
            ? Visibility.Visible
            : Visibility.Collapsed;

        AccentColorBanner.Visibility = ConfigService.IsWindowsAutoAccentColorEnabled()
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void LoadGlobalSettingsToUi()
    {
        _suppressEvents = true;
        try
        {
            int posIdx = Array.FindIndex(PositionItems, p => p.Position == _config.Position);
            PositionCombo.SelectedIndex = posIdx >= 0 ? posIdx : 0;
            ShareImagesToggle.IsChecked = _config.ShareImagesAcrossMonitors;
            PauseFullscreenToggle.IsChecked = _config.PauseOnFullscreen;
            AutoStartToggle.IsChecked = _config.AutoStart;
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void RefreshMonitors()
    {
        if (_wallpaperService == null)
        {
            return;
        }

        List<MonitorInfo> monitors;
        try
        {
            monitors = _wallpaperService.GetConnectedMonitors();
        }
        catch (Exception ex)
        {
            ConfigService.LogError("SettingsWindow.RefreshMonitors", ex);
            monitors = new List<MonitorInfo>();
        }

        ApplyMonitorList(monitors, syncThumbnails: false);
    }

    private void RefreshMonitorMetadataOnly(bool onlyIfChanged = false)
    {
        if (_wallpaperService == null)
        {
            return;
        }

        List<MonitorInfo> latest;
        try
        {
            latest = _wallpaperService.GetConnectedMonitors();
        }
        catch (Exception ex)
        {
            ConfigService.LogError("SettingsWindow.RefreshMonitorMetadataOnly", ex);
            return;
        }

        bool wallpaperChanged = latest.Count != _lastShownWallpapers.Count;
        if (!wallpaperChanged)
        {
            foreach (var m in latest)
            {
                if (!_lastShownWallpapers.TryGetValue(m.DevicePath, out var prev) ||
                    !string.Equals(prev, m.CurrentWallpaper, StringComparison.OrdinalIgnoreCase))
                {
                    wallpaperChanged = true;
                    break;
                }
            }
        }

        if (onlyIfChanged && !wallpaperChanged)
        {
            return;
        }

        _monitors = latest;
        _lastShownWallpapers.Clear();
        foreach (var m in latest)
        {
            _lastShownWallpapers[m.DevicePath] = m.CurrentWallpaper;
        }

        RebuildMonitorCards(syncThumbnails: false);

        var selected = GetSelectedMonitorInfo();
        var mc = GetSelectedMonitorConfig();
        if (selected == null || mc == null)
        {
            return;
        }

        var currentWp = selected.CurrentWallpaper;
        if (mc.Mode == MonitorMode.Slideshow)
        {
            foreach (var card in _imageCards)
            {
                card.IsActive = !string.IsNullOrWhiteSpace(currentWp) &&
                    string.Equals(card.FullPath, currentWp, StringComparison.OrdinalIgnoreCase);
            }
        }
        else if (mc.Mode == MonitorMode.Static && _config.ShareImagesAcrossMonitors)
        {
            foreach (var card in _staticSharedCards)
            {
                card.IsActive = !string.IsNullOrWhiteSpace(mc.StaticImagePath) &&
                    string.Equals(card.FullPath, mc.StaticImagePath, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private void ApplyMonitorList(List<MonitorInfo> monitors, bool syncThumbnails)
    {
        _monitors = monitors;
        _lastShownWallpapers.Clear();
        foreach (var m in monitors)
        {
            _lastShownWallpapers[m.DevicePath] = m.CurrentWallpaper;
        }

        if (_monitors.Count > 0)
        {
            bool stillExists = _selectedDevicePath != null &&
                _monitors.Any(m => string.Equals(m.DevicePath, _selectedDevicePath, StringComparison.OrdinalIgnoreCase));
            if (!stillExists)
            {
                _selectedDevicePath = _monitors[0].DevicePath;
            }
        }
        else
        {
            _selectedDevicePath = null;
        }

        RebuildMonitorCards(syncThumbnails);
        LoadSelectedMonitorToUi(syncThumbnails);
    }

    private void RebuildMonitorCards(bool syncThumbnails = false)
    {
        _monitorCards.Clear();

        foreach (var monitor in _monitors)
        {
            var mc = _config.Monitors.TryGetValue(monitor.DevicePath, out var existing) ? existing : null;
            var mode = mc?.Mode ?? MonitorMode.None;
            bool isSelected = string.Equals(monitor.DevicePath, _selectedDevicePath, StringComparison.OrdinalIgnoreCase);

            var card = new MonitorCardVm
            {
                Info = monitor,
                CardBackground = isSelected ? SelectedCardBg : NormalCardBg,
                CardBorderBrush = isSelected ? SelectedCardBorder : NormalCardBorder,
                CardBorderThickness = isSelected ? new Thickness(2) : new Thickness(1)
            };

            switch (mode)
            {
                case MonitorMode.Static:
                    card.ModeBadgeText = "1枚固定";
                    card.ModeBadgeBackground = ModeStaticBg;
                    card.ModeBadgeBorder = ModeStaticBorder;
                    card.ModeBadgeForeground = ModeStaticFg;
                    break;
                case MonitorMode.Slideshow:
                    var orderTag = mc!.GetEffectiveOrder() == PlaybackOrder.Sequential ? "順番" : "ランダム";
                    card.ModeBadgeText = $"{orderTag} · {FormatInterval(mc.GetClampedIntervalSeconds())}";
                    card.ModeBadgeBackground = ModeSlideBg;
                    card.ModeBadgeBorder = ModeSlideBorder;
                    card.ModeBadgeForeground = ModeSlideFg;
                    break;
                default:
                    card.ModeBadgeText = "管理しない";
                    card.ModeBadgeBackground = ModeNoneBg;
                    card.ModeBadgeBorder = ModeNoneBorder;
                    card.ModeBadgeForeground = ModeNoneFg;
                    break;
            }

            _monitorCards.Add(card);

            string? previewSource = mode == MonitorMode.Static && !string.IsNullOrWhiteSpace(mc?.StaticImagePath)
                ? mc.StaticImagePath
                : monitor.CurrentWallpaper;

            if (WicThumbnailLoader.TryGetMemoryCached(previewSource, 280, out var memBmp) && memBmp != null)
            {
                card.Thumbnail = memBmp;
            }
            else if (syncThumbnails)
            {
                card.Thumbnail = WicThumbnailLoader.LoadThumbnailSync(previewSource, 280);
            }
            else if (!string.IsNullOrWhiteSpace(previewSource))
            {
                _ = LoadMonitorCardThumbAsync(card, previewSource);
            }
        }
    }

    private async Task LoadMonitorCardThumbAsync(MonitorCardVm card, string path)
    {
        var bmp = await WicThumbnailLoader.LoadThumbnailAsync(path, 280);
        if (bmp != null)
        {
            Dispatcher.Invoke(() => card.Thumbnail = bmp);
        }
    }

    private void LoadSelectedMonitorToUi(bool syncThumbnails = false)
    {
        _suppressEvents = true;
        try
        {
            var monitor = GetSelectedMonitorInfo();
            if (monitor == null)
            {
                SelectedMonitorTitle.Text = "モニターが見つかりません";
                SelectedMonitorSubtitle.Text = string.Empty;
                PanelNone.Visibility = Visibility.Visible;
                PanelStatic.Visibility = Visibility.Collapsed;
                PanelSlideshow.Visibility = Visibility.Collapsed;
                return;
            }

            SelectedMonitorTitle.Text = monitor.Label;
            SelectedMonitorSubtitle.Text = monitor.Subtitle;

            var mc = _config.GetOrCreateMonitor(monitor.DevicePath);
            ModeNoneRadio.IsChecked = mc.Mode == MonitorMode.None;
            ModeStaticRadio.IsChecked = mc.Mode == MonitorMode.Static;
            ModeSlideshowRadio.IsChecked = mc.Mode == MonitorMode.Slideshow;

            UpdateModePanels(mc.Mode);

            StaticSharedPanel.Visibility = _config.ShareImagesAcrossMonitors ? Visibility.Visible : Visibility.Collapsed;
            StaticSeparatePanel.Visibility = _config.ShareImagesAcrossMonitors ? Visibility.Collapsed : Visibility.Visible;

            if (_config.ShareImagesAcrossMonitors)
            {
                ReloadStaticSharedCards(mc, syncThumbnails);
            }
            else
            {
                StaticPathText.Text = string.IsNullOrWhiteSpace(mc.StaticImagePath) ? "未選択" : mc.StaticImagePath;
                LoadStaticPreview(mc.StaticImagePath, syncThumbnails);
            }

            int secs = mc.GetClampedIntervalSeconds();
            if (secs >= 60 && secs % 60 == 0)
            {
                IntervalUnitCombo.SelectedIndex = 1;
                IntervalTextBox.Text = (secs / 60).ToString();
            }
            else
            {
                IntervalUnitCombo.SelectedIndex = 0;
                IntervalTextBox.Text = secs.ToString();
            }

            var order = mc.GetEffectiveOrder();
            OrderSequentialRadio.IsChecked = order == PlaybackOrder.Sequential;
            OrderRandomRadio.IsChecked = order != PlaybackOrder.Sequential;
            UpdateSlideshowHintText(order);

            ReloadSlideshowCards(mc, monitor.CurrentWallpaper, syncThumbnails);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void UpdateModePanels(MonitorMode mode)
    {
        PanelNone.Visibility = mode == MonitorMode.None ? Visibility.Visible : Visibility.Collapsed;
        PanelStatic.Visibility = mode == MonitorMode.Static ? Visibility.Visible : Visibility.Collapsed;
        PanelSlideshow.Visibility = mode == MonitorMode.Slideshow ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSlideshowHintText(PlaybackOrder order)
    {
        SlideshowHintText.Text = order == PlaybackOrder.Sequential
            ? "カードをドラッグまたは ◀▶ で順番を並び替えできます"
            : "画像やフォルダを下にドロップ可（ドラッグで並び替え可）";
    }

    private void LoadStaticPreview(string? path, bool sync = false)
    {
        _staticLoadCts?.Cancel();
        _staticLoadCts?.Dispose();
        _staticLoadCts = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            StaticPreviewImage.Source = null;
            StaticEmptyHint.Visibility = Visibility.Visible;
            return;
        }

        if (sync)
        {
            var bmp = WicThumbnailLoader.LoadThumbnailSync(path, 760);
            StaticPreviewImage.Source = bmp;
            StaticEmptyHint.Visibility = bmp == null ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        var cts = new CancellationTokenSource();
        _staticLoadCts = cts;
        _ = Task.Run(async () =>
        {
            var bmp = await WicThumbnailLoader.LoadThumbnailAsync(path, 760, cts.Token);
            if (!cts.IsCancellationRequested)
            {
                Dispatcher.Invoke(() =>
                {
                    if (!cts.IsCancellationRequested)
                    {
                        StaticPreviewImage.Source = bmp;
                        StaticEmptyHint.Visibility = bmp == null ? Visibility.Visible : Visibility.Collapsed;
                    }
                });
            }
        });
    }

    private void ReloadStaticSharedCards(MonitorConfig mc, bool sync = false)
    {
        _thumbLoadCts?.Cancel();
        _thumbLoadCts?.Dispose();
        _thumbLoadCts = new CancellationTokenSource();
        var ct = _thumbLoadCts.Token;

        _staticSharedCards.Clear();
        var uncachedPaths = new List<string>();
        var cardMap = new Dictionary<string, List<ImageCardVm>>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in _config.SharedImages)
        {
            var isFixed = !string.IsNullOrWhiteSpace(mc.StaticImagePath) &&
                string.Equals(path, mc.StaticImagePath, StringComparison.OrdinalIgnoreCase);

            var card = new ImageCardVm
            {
                FullPath = path,
                IsActive = isFixed
            };

            if (WicThumbnailLoader.TryGetMemoryCached(path, CardDecodeWidth, out var memBmp) && memBmp != null)
            {
                card.Thumbnail = memBmp;
            }
            else if (sync)
            {
                card.Thumbnail = WicThumbnailLoader.LoadThumbnailSync(path, CardDecodeWidth, ct);
            }
            else
            {
                uncachedPaths.Add(path);
                if (!cardMap.TryGetValue(path, out var list))
                {
                    list = new List<ImageCardVm>();
                    cardMap[path] = list;
                }
                list.Add(card);
            }

            _staticSharedCards.Add(card);
        }

        StaticSharedCountText.Text = $"共有画像: {_config.SharedImages.Count}枚";
        StaticSharedEmptyHint.Visibility = _config.SharedImages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (!sync && uncachedPaths.Count > 0)
        {
            _ = LoadImageCardsParallelAsync(uncachedPaths, cardMap, CardDecodeWidth, ct);
        }
    }

    private void ReloadSlideshowCards(MonitorConfig mc, string? currentWallpaper, bool sync = false)
    {
        _thumbLoadCts?.Cancel();
        _thumbLoadCts?.Dispose();
        _thumbLoadCts = new CancellationTokenSource();
        var ct = _thumbLoadCts.Token;

        var images = _config.GetEffectiveSlideshowImages(mc);
        var showOrder = mc.GetEffectiveOrder() == PlaybackOrder.Sequential;

        _imageCards.Clear();
        var uncachedPaths = new List<string>();
        var cardMap = new Dictionary<string, List<ImageCardVm>>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < images.Count; i++)
        {
            var path = images[i];
            var isActive = !string.IsNullOrWhiteSpace(currentWallpaper) &&
                string.Equals(path, currentWallpaper, StringComparison.OrdinalIgnoreCase);

            var card = new ImageCardVm
            {
                FullPath = path,
                IsActive = isActive,
                OrderNumber = i + 1,
                ShowOrderControls = showOrder
            };

            if (WicThumbnailLoader.TryGetMemoryCached(path, CardDecodeWidth, out var memBmp) && memBmp != null)
            {
                card.Thumbnail = memBmp;
            }
            else if (sync)
            {
                card.Thumbnail = WicThumbnailLoader.LoadThumbnailSync(path, CardDecodeWidth, ct);
            }
            else
            {
                uncachedPaths.Add(path);
                if (!cardMap.TryGetValue(path, out var list))
                {
                    list = new List<ImageCardVm>();
                    cardMap[path] = list;
                }
                list.Add(card);
            }

            _imageCards.Add(card);
        }

        var countLabel = _config.ShareImagesAcrossMonitors ? "共有画像" : "登録画像";
        ImageCountText.Text = $"{countLabel}: {images.Count}枚";
        SlideshowEmptyHint.Visibility = images.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (!sync && uncachedPaths.Count > 0)
        {
            _ = LoadImageCardsParallelAsync(uncachedPaths, cardMap, CardDecodeWidth, ct);
        }
    }

    private void RefreshOrderMetadata(MonitorConfig mc)
    {
        bool showOrder = mc.GetEffectiveOrder() == PlaybackOrder.Sequential;
        for (int i = 0; i < _imageCards.Count; i++)
        {
            _imageCards[i].OrderNumber = i + 1;
            _imageCards[i].ShowOrderControls = showOrder;
        }
    }

    private async Task LoadImageCardsParallelAsync(
        List<string> paths,
        Dictionary<string, List<ImageCardVm>> cardMap,
        int decodeWidth,
        CancellationToken ct)
    {
        try
        {
            await WicThumbnailLoader.LoadBatchParallelAsync(
                paths,
                decodeWidth,
                (loadedPath, bmp) =>
                {
                    if (ct.IsCancellationRequested)
                    {
                        return;
                    }

                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!ct.IsCancellationRequested && cardMap.TryGetValue(loadedPath, out var targets))
                        {
                            foreach (var card in targets)
                            {
                                card.Thumbnail = bmp;
                            }
                        }
                    }, DispatcherPriority.Render);
                },
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelled due to monitor switch or reload
        }
    }

    private MonitorConfig? GetSelectedMonitorConfig()
    {
        return string.IsNullOrWhiteSpace(_selectedDevicePath)
            ? null
            : _config.GetOrCreateMonitor(_selectedDevicePath);
    }

    private MonitorInfo? GetSelectedMonitorInfo()
    {
        return _monitors.FirstOrDefault(m =>
            string.Equals(m.DevicePath, _selectedDevicePath, StringComparison.OrdinalIgnoreCase));
    }

    private void TriggerAutoSave(string? toastMessage = null)
    {
        if (_isPreviewMode || _onSaveAndApply == null)
        {
            return;
        }

        try
        {
            _onSaveAndApply(_config.Clone());
            UpdateAlertBanners();
            RefreshMonitorMetadataOnly();
            ApplyControllerStatus();

            if (ConfigService.IsWallpaperEngineRunning())
            {
                ShowToast("✓ 自動保存しました（Wallpaper Engine終了後に表示）");
            }
            else if (!string.IsNullOrEmpty(toastMessage))
            {
                ShowToast(toastMessage);
            }
            else
            {
                ShowToast("✓ 自動保存・反映しました");
            }
        }
        catch (Exception ex)
        {
            ConfigService.LogError("SettingsWindow.TriggerAutoSave", ex);
            ShowToast($"保存エラー: {ex.Message}", isError: true);
        }
    }

    private void ShowToast(string message, bool isError = false)
    {
        ToastText.Foreground = new SolidColorBrush(isError
            ? WpfColor.FromRgb(252, 165, 165)
            : WpfColor.FromRgb(52, 211, 153));
        ToastText.Text = message;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void OnMonitorCardClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string devicePath)
        {
            _selectedDevicePath = devicePath;
            RebuildMonitorCards();
            LoadSelectedMonitorToUi();
        }
    }

    private void OnModeRadioChecked(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        var mc = GetSelectedMonitorConfig();
        if (mc == null)
        {
            return;
        }

        if (ModeStaticRadio.IsChecked == true)
        {
            mc.Mode = MonitorMode.Static;
        }
        else if (ModeSlideshowRadio.IsChecked == true)
        {
            mc.Mode = MonitorMode.Slideshow;
        }
        else
        {
            mc.Mode = MonitorMode.None;
        }

        LoadSelectedMonitorToUi();
        RebuildMonitorCards();
        TriggerAutoSave("✓ モードを変更・保存しました");
    }

    private void OnStaticCardClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep))
        {
            return;
        }

        if (sender is FrameworkElement fe && fe.Tag is string path)
        {
            SetStaticImage(path);
        }
    }

    private static bool IsInsideButton(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current != null)
        {
            if (current is System.Windows.Controls.Button)
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void OnBrowseStaticImageClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "固定表示する画像を選択",
            Filter = "画像ファイル|*.jpg;*.jpeg;*.png;*.bmp;*.jfif;*.tif;*.tiff;*.webp|すべてのファイル|*.*",
            Multiselect = false
        };

        if (dlg.ShowDialog(this) == true)
        {
            SetStaticImage(dlg.FileName);
        }
    }

    private void OnClearStaticImageClick(object sender, RoutedEventArgs e)
    {
        var mc = GetSelectedMonitorConfig();
        if (mc == null)
        {
            return;
        }

        mc.StaticImagePath = null;
        StaticPathText.Text = "未選択";

        if (_config.ShareImagesAcrossMonitors)
        {
            foreach (var card in _staticSharedCards)
            {
                card.IsActive = false;
            }
        }
        else
        {
            LoadStaticPreview(null);
        }

        RebuildMonitorCards();
        TriggerAutoSave("✓ 固定画像を解除・保存しました");
    }

    private void SetStaticImage(string path)
    {
        var mc = GetSelectedMonitorConfig();
        if (mc == null)
        {
            return;
        }

        mc.StaticImagePath = path;
        StaticPathText.Text = path;

        if (_config.ShareImagesAcrossMonitors)
        {
            foreach (var card in _staticSharedCards)
            {
                card.IsActive = string.Equals(card.FullPath, path, StringComparison.OrdinalIgnoreCase);
            }
        }
        else
        {
            LoadStaticPreview(path);
        }

        RebuildMonitorCards();
        TriggerAutoSave("✓ 固定画像を反映・保存しました");
    }

    private void OnStaticDragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Copy
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void OnStaticDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] dropped || dropped.Length == 0)
        {
            return;
        }

        if (_config.ShareImagesAcrossMonitors)
        {
            var added = AddPathsToActiveLibrary(dropped, out var firstValidImage);
            if (firstValidImage != null)
            {
                SetStaticImage(firstValidImage);
            }
            else if (added > 0)
            {
                TriggerAutoSave($"✓ {added}枚の画像を追加・保存しました");
            }
        }
        else
        {
            var first = dropped.FirstOrDefault(p => File.Exists(p) && ConfigService.IsSupportedImage(p));
            if (first != null)
            {
                SetStaticImage(first);
            }
        }
    }

    private void OnIntervalChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        _intervalDebounceTimer.Stop();
        _intervalDebounceTimer.Start();
    }

    private void OnIntervalLostFocus(object sender, RoutedEventArgs e)
    {
        if (_intervalDebounceTimer.IsEnabled)
        {
            _intervalDebounceTimer.Stop();
            CommitIntervalInputAndSave();
        }
    }

    private void OnIntervalUnitChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        CommitIntervalInputAndSave();
    }

    private void CommitIntervalInputAndSave()
    {
        var mc = GetSelectedMonitorConfig();
        if (mc == null)
        {
            return;
        }

        if (int.TryParse(IntervalTextBox.Text.Trim(), out int val) && val > 0)
        {
            bool isMinutes = IntervalUnitCombo.SelectedIndex == 1;
            int totalSeconds = Math.Clamp(isMinutes ? val * 60 : val, MonitorConfig.MinIntervalSeconds, MonitorConfig.MaxIntervalSeconds);
            if (mc.IntervalSeconds != totalSeconds)
            {
                mc.IntervalSeconds = totalSeconds;
                RebuildMonitorCards();
                TriggerAutoSave($"✓ 切替間隔を {FormatInterval(totalSeconds)} に保存しました");
            }
        }
    }

    private void OnPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn ||
            !int.TryParse(btn.Tag?.ToString(), out int seconds))
        {
            return;
        }

        var mc = GetSelectedMonitorConfig();
        if (mc == null)
        {
            return;
        }

        _intervalDebounceTimer.Stop();
        mc.IntervalSeconds = Math.Clamp(seconds, MonitorConfig.MinIntervalSeconds, MonitorConfig.MaxIntervalSeconds);
        _suppressEvents = true;
        try
        {
            if (seconds >= 60 && seconds % 60 == 0)
            {
                IntervalUnitCombo.SelectedIndex = 1;
                IntervalTextBox.Text = (seconds / 60).ToString();
            }
            else
            {
                IntervalUnitCombo.SelectedIndex = 0;
                IntervalTextBox.Text = seconds.ToString();
            }
        }
        finally
        {
            _suppressEvents = false;
        }

        RebuildMonitorCards();
        TriggerAutoSave($"✓ 切替間隔を {FormatInterval(mc.IntervalSeconds)} に保存しました");
    }

    private void OnPlaybackOrderRadioChecked(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        var mc = GetSelectedMonitorConfig();
        if (mc == null)
        {
            return;
        }

        var order = OrderSequentialRadio.IsChecked == true
            ? PlaybackOrder.Sequential
            : PlaybackOrder.ShuffleNoRepeat;

        mc.SetOrder(order);
        UpdateSlideshowHintText(order);
        RefreshOrderMetadata(mc);
        RebuildMonitorCards();

        var label = order == PlaybackOrder.Sequential ? "順番通り" : "ランダム";
        TriggerAutoSave($"✓ 再生順を「{label}」に保存しました");
    }

    // --- Drag-to-reorder & ◀▶ nudge handlers ---

    private void OnSlideCardMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep))
        {
            _draggedCardPath = null;
            return;
        }

        if (sender is FrameworkElement fe && fe.Tag is string path)
        {
            _dragStartPoint = e.GetPosition(this);
            _draggedCardPath = path;
        }
    }

    private void OnSlideCardMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || string.IsNullOrEmpty(_draggedCardPath))
        {
            return;
        }

        var currentPos = e.GetPosition(this);
        var diff = _dragStartPoint - currentPos;

        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            var path = _draggedCardPath;
            _draggedCardPath = null;
            if (sender is DependencyObject dragSource)
            {
                var data = new System.Windows.DataObject(ReorderDataFormat, path);
                DragDrop.DoDragDrop(dragSource, data, System.Windows.DragDropEffects.Move);
            }
        }
    }

    private void OnSlideCardDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(ReorderDataFormat))
        {
            e.Effects = System.Windows.DragDropEffects.Move;
            if (sender is FrameworkElement fe && fe.DataContext is ImageCardVm targetCard)
            {
                targetCard.IsDropTarget = true;
            }
            e.Handled = true;
        }
        else if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OnSlideCardDragLeave(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ImageCardVm targetCard)
        {
            targetCard.IsDropTarget = false;
        }
    }

    private void OnSlideCardDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ImageCardVm targetCard)
        {
            targetCard.IsDropTarget = false;

            if (e.Data.GetDataPresent(ReorderDataFormat) &&
                e.Data.GetData(ReorderDataFormat) is string sourcePath)
            {
                MoveImageToTarget(sourcePath, targetCard.FullPath);
                e.Handled = true;
                return;
            }
        }

        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths)
        {
            var added = AddPathsToActiveLibrary(paths, out _);
            if (added > 0)
            {
                TriggerAutoSave($"✓ {added}枚の画像を追加・保存しました");
            }
            e.Handled = true;
        }
    }

    private void OnMoveImageLeftClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string path)
        {
            MoveImageByDelta(path, -1);
        }
    }

    private void OnMoveImageRightClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string path)
        {
            MoveImageByDelta(path, +1);
        }
    }

    private void MoveImageByDelta(string path, int delta)
    {
        var mc = GetSelectedMonitorConfig();
        if (mc == null)
        {
            return;
        }

        var list = _config.GetEffectiveSlideshowImages(mc);
        int oldIdx = list.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (oldIdx < 0)
        {
            return;
        }

        int newIdx = Math.Clamp(oldIdx + delta, 0, list.Count - 1);
        if (newIdx == oldIdx)
        {
            return;
        }

        ReorderImageIndex(mc, list, oldIdx, newIdx);
    }

    private void MoveImageToTarget(string sourcePath, string targetPath)
    {
        if (string.Equals(sourcePath, targetPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var mc = GetSelectedMonitorConfig();
        if (mc == null)
        {
            return;
        }

        var list = _config.GetEffectiveSlideshowImages(mc);
        int oldIdx = list.FindIndex(p => string.Equals(p, sourcePath, StringComparison.OrdinalIgnoreCase));
        int newIdx = list.FindIndex(p => string.Equals(p, targetPath, StringComparison.OrdinalIgnoreCase));
        if (oldIdx < 0 || newIdx < 0 || oldIdx == newIdx)
        {
            return;
        }

        ReorderImageIndex(mc, list, oldIdx, newIdx);
    }

    private void ReorderImageIndex(MonitorConfig mc, List<string> list, int oldIdx, int newIdx)
    {
        var item = list[oldIdx];
        list.RemoveAt(oldIdx);
        list.Insert(newIdx, item);

        if (oldIdx < _imageCards.Count && newIdx < _imageCards.Count)
        {
            _imageCards.Move(oldIdx, newIdx);
        }

        RefreshOrderMetadata(mc);

        if (_config.ShareImagesAcrossMonitors && _staticSharedCards.Count == list.Count)
        {
            _staticSharedCards.Move(oldIdx, newIdx);
        }

        TriggerAutoSave("✓ 並び順を保存しました");
    }

    private void OnAddImagesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "画像を追加（複数選択可）",
                Filter = "画像ファイル|*.jpg;*.jpeg;*.png;*.bmp;*.jfif;*.tif;*.tiff;*.webp|すべてのファイル|*.*",
                Multiselect = true
            };

            if (dlg.ShowDialog(this) == true)
            {
                var added = AddPathsToActiveLibrary(dlg.FileNames, out _);
                if (added > 0)
                {
                    TriggerAutoSave($"✓ {added}枚の画像を追加・保存しました");
                }
            }
        }
        catch (Exception ex)
        {
            ConfigService.LogError("SettingsWindow.OnAddImagesClick", ex);
            ShowToast($"画像の追加でエラーが発生しました: {ex.Message}", isError: true);
        }
    }

    private void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "画像が入ったフォルダを選択"
            };

            if (dlg.ShowDialog(this) == true)
            {
                var added = AddPathsToActiveLibrary(new[] { dlg.FolderName }, out _);
                if (added > 0)
                {
                    TriggerAutoSave($"✓ {added}枚の画像を追加・保存しました");
                }
            }
        }
        catch (Exception ex)
        {
            ConfigService.LogError("SettingsWindow.OnAddFolderClick", ex);
            ShowToast($"フォルダの追加でエラーが発生しました: {ex.Message}", isError: true);
        }
    }

    private void OnSlideshowDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(ReorderDataFormat))
        {
            e.Effects = System.Windows.DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Copy
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void OnSlideshowDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(ReorderDataFormat))
        {
            return;
        }

        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths)
        {
            var added = AddPathsToActiveLibrary(paths, out _);
            if (added > 0)
            {
                TriggerAutoSave($"✓ {added}枚の画像を追加・保存しました");
            }
        }
    }

    private int AddPathsToActiveLibrary(IEnumerable<string> paths, out string? firstValidImage)
    {
        firstValidImage = null;
        var mc = GetSelectedMonitorConfig();
        if (mc == null)
        {
            return 0;
        }

        var targetList = _config.GetEffectiveSlideshowImages(mc);
        var existing = new HashSet<string>(targetList, StringComparer.OrdinalIgnoreCase);
        var addedPaths = new List<string>();
        var currentWallpaper = GetSelectedMonitorInfo()?.CurrentWallpaper;

        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                foreach (var img in ConfigService.EnumerateImagesInFolder(path))
                {
                    firstValidImage ??= img;
                    if (existing.Add(img))
                    {
                        targetList.Add(img);
                        addedPaths.Add(img);
                    }
                }
            }
            else if (File.Exists(path) && ConfigService.IsSupportedImage(path))
            {
                firstValidImage ??= path;
                if (existing.Add(path))
                {
                    targetList.Add(path);
                    addedPaths.Add(path);
                }
            }
        }

        if (addedPaths.Count == 0)
        {
            return 0;
        }

        var activeCollection = mc.Mode == MonitorMode.Static && _config.ShareImagesAcrossMonitors
            ? _staticSharedCards
            : _imageCards;

        bool showOrder = mc.Mode == MonitorMode.Slideshow && mc.GetEffectiveOrder() == PlaybackOrder.Sequential;
        var uncached = new List<string>();
        var cardMap = new Dictionary<string, List<ImageCardVm>>(StringComparer.OrdinalIgnoreCase);

        foreach (var img in addedPaths)
        {
            bool isActive = mc.Mode == MonitorMode.Static
                ? !string.IsNullOrWhiteSpace(mc.StaticImagePath) &&
                  string.Equals(img, mc.StaticImagePath, StringComparison.OrdinalIgnoreCase)
                : !string.IsNullOrWhiteSpace(currentWallpaper) &&
                  string.Equals(img, currentWallpaper, StringComparison.OrdinalIgnoreCase);

            var card = new ImageCardVm
            {
                FullPath = img,
                IsActive = isActive,
                OrderNumber = activeCollection.Count + 1,
                ShowOrderControls = showOrder
            };

            if (WicThumbnailLoader.TryGetMemoryCached(img, CardDecodeWidth, out var memBmp) && memBmp != null)
            {
                card.Thumbnail = memBmp;
            }
            else
            {
                uncached.Add(img);
                cardMap[img] = new List<ImageCardVm> { card };
            }

            activeCollection.Add(card);
        }

        UpdateLibraryCountLabels(mc);

        if (uncached.Count > 0)
        {
            _thumbLoadCts ??= new CancellationTokenSource();
            _ = LoadImageCardsParallelAsync(uncached, cardMap, CardDecodeWidth, _thumbLoadCts.Token);
        }

        return addedPaths.Count;
    }

    private void OnRemoveSingleImageClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string path)
        {
            return;
        }

        var mc = GetSelectedMonitorConfig();
        if (mc == null)
        {
            return;
        }

        var targetList = _config.GetEffectiveSlideshowImages(mc);
        targetList.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

        if (_config.ShareImagesAcrossMonitors)
        {
            foreach (var mon in _config.Monitors.Values)
            {
                if (string.Equals(mon.StaticImagePath, path, StringComparison.OrdinalIgnoreCase))
                {
                    mon.StaticImagePath = null;
                }
            }
        }

        var slideCard = _imageCards.FirstOrDefault(c => string.Equals(c.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (slideCard != null)
        {
            _imageCards.Remove(slideCard);
        }

        var staticCard = _staticSharedCards.FirstOrDefault(c => string.Equals(c.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (staticCard != null)
        {
            _staticSharedCards.Remove(staticCard);
        }

        RefreshOrderMetadata(mc);
        UpdateLibraryCountLabels(mc);
        TriggerAutoSave("✓ 画像を削除・保存しました");
    }

    private void OnClearImagesClick(object sender, RoutedEventArgs e)
    {
        var mc = GetSelectedMonitorConfig();
        if (mc == null)
        {
            return;
        }

        var targetList = _config.GetEffectiveSlideshowImages(mc);
        if (targetList.Count == 0)
        {
            return;
        }

        targetList.Clear();
        _imageCards.Clear();
        if (_config.ShareImagesAcrossMonitors)
        {
            _staticSharedCards.Clear();
        }

        UpdateLibraryCountLabels(mc);
        TriggerAutoSave("✓ 画像リストをクリア・保存しました");
    }

    private void UpdateLibraryCountLabels(MonitorConfig mc)
    {
        var count = _config.GetEffectiveSlideshowImages(mc).Count;
        var label = _config.ShareImagesAcrossMonitors ? "共有画像" : "登録画像";
        ImageCountText.Text = $"{label}: {count}枚";
        SlideshowEmptyHint.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;

        StaticSharedCountText.Text = $"共有画像: {_config.SharedImages.Count}枚";
        StaticSharedEmptyHint.Visibility = _config.SharedImages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnShareImagesToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        bool share = ShareImagesToggle.IsChecked == true;
        _config.ShareImagesAcrossMonitors = share;

        if (share)
        {
            _config.MergeAllMonitorImagesIntoShared();
            LoadSelectedMonitorToUi();
            TriggerAutoSave("✓ モニター間で画像を共有しました");
        }
        else
        {
            _config.SeedSeparateListsFromSharedIfEmpty();
            LoadSelectedMonitorToUi();
            TriggerAutoSave("✓ モニターごとに画像を分ける設定にしました");
        }
    }

    private void OnPositionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || PositionCombo.SelectedIndex < 0)
        {
            return;
        }

        _config.Position = PositionItems[PositionCombo.SelectedIndex].Position;
        TriggerAutoSave("✓ 表示方法を変更・保存しました");
    }

    private void OnGlobalOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        _config.PauseOnFullscreen = PauseFullscreenToggle.IsChecked == true;
        _config.AutoStart = AutoStartToggle.IsChecked == true;
        TriggerAutoSave("✓ 設定を自動保存しました");
    }

    private void OnIdentifyMonitorsClick(object sender, RoutedEventArgs e)
    {
        if (_monitors.Count > 0)
        {
            MonitorIdentifyOverlay.ShowOverlays(_monitors, this);
        }
    }

    private void OnRefreshMonitorsClick(object sender, RoutedEventArgs e)
    {
        RefreshMonitors();
        UpdateAlertBanners();
        ShowToast($"モニターを {_monitors.Count} 台検出しました");
    }

    private void OnRecheckAlertsClick(object sender, RoutedEventArgs e)
    {
        UpdateAlertBanners();
        if (WallpaperEngineBanner.Visibility == Visibility.Collapsed)
        {
            ShowToast("✓ Wallpaper Engine の終了を確認しました");
        }
        else
        {
            ShowToast("Wallpaper Engine はまだ起動中です", isError: true);
        }
    }

    private void OnOpenAccentColorSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:colors") { UseShellExecute = true });
        }
        catch
        {
            // Ignore
        }
    }

    private void OnAdvanceNowClick(object sender, RoutedEventArgs e)
    {
        if (_selectedDevicePath == null)
        {
            return;
        }

        int monIdx = _monitors.FindIndex(m => string.Equals(m.DevicePath, _selectedDevicePath, StringComparison.OrdinalIgnoreCase));
        var targetParam = monIdx >= 0 ? new IntPtr(monIdx) : new IntPtr(IpcProtocol.AllMonitorsParam);
        if (IpcProtocol.SendCommand(IpcProtocol.CmdAdvanceNow, targetParam))
        {
            ShowToast("✓ 次の画像に切り替えました");
        }
        else
        {
            ShowToast("常駐サービスに接続できませんでした", isError: true);
        }
    }

    private void OnPauseToggleClick(object sender, RoutedEventArgs e)
    {
        if (IpcProtocol.SendCommand(IpcProtocol.CmdTogglePause))
        {
            ShowToast(_isPaused ? "再開しました" : "一時停止しました");
        }
        else
        {
            ShowToast("常駐サービスに接続できませんでした", isError: true);
        }
    }

    private void OnCloseToTrayClick(object sender, RoutedEventArgs e)
    {
        if (_intervalDebounceTimer.IsEnabled)
        {
            _intervalDebounceTimer.Stop();
            CommitIntervalInputAndSave();
        }
        Close();
    }

    private void ApplyControllerStatus()
    {
        if (_isPreviewMode)
        {
            return;
        }

        var state = IpcProtocol.QueryState();
        _isPaused = state.IsPaused;
        _isFullscreenWaiting = state.IsWaitingForFullscreenExit;

        if (_isPaused)
        {
            StatusBadgeText.Text = "一時停止中";
            StatusBadgeText.Foreground = new SolidColorBrush(WpfColor.FromRgb(253, 230, 138));
            StatusDot.Fill = new SolidColorBrush(WpfColor.FromRgb(245, 158, 11));
            StatusBadgeBorder.Background = new SolidColorBrush(WpfColor.FromRgb(28, 23, 15));
            StatusBadgeBorder.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(74, 56, 26));
            PauseToggleButton.Content = "再開";
        }
        else if (_isFullscreenWaiting)
        {
            StatusBadgeText.Text = "フルスクリーン待機中";
            StatusBadgeText.Foreground = new SolidColorBrush(WpfColor.FromRgb(186, 230, 253));
            StatusDot.Fill = new SolidColorBrush(WpfColor.FromRgb(56, 189, 248));
            StatusBadgeBorder.Background = new SolidColorBrush(WpfColor.FromRgb(15, 25, 36));
            StatusBadgeBorder.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(34, 62, 88));
            PauseToggleButton.Content = "一時停止";
        }
        else
        {
            StatusBadgeText.Text = state.IsRunning ? "稼働中" : "待機中";
            StatusBadgeText.Foreground = new SolidColorBrush(WpfColor.FromRgb(226, 232, 240));
            StatusDot.Fill = new SolidColorBrush(WpfColor.FromRgb(34, 197, 94));
            StatusBadgeBorder.Background = new SolidColorBrush(WpfColor.FromRgb(20, 25, 34));
            StatusBadgeBorder.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(39, 49, 66));
            PauseToggleButton.Content = "一時停止";
        }
    }

    private static string FormatInterval(int seconds)
    {
        if (seconds % 3600 == 0)
        {
            return $"{seconds / 3600}時間";
        }

        if (seconds % 60 == 0)
        {
            return $"{seconds / 60}分";
        }

        return $"{seconds}秒";
    }
}
