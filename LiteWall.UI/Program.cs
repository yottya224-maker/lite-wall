using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteWall.Interop;
using LiteWall.Models;
using LiteWall.Services;
using LiteWall.UI.Wpf;

namespace LiteWall;

internal static class UiProgram
{
    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                ConfigService.LogError("UI.AppDomain.UnhandledException", ex);
            }
        };

        // One-shot headless cache warm mode: --warm-cache
        if (args.Length >= 1 && string.Equals(args[0], "--warm-cache", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var ws = new WallpaperService();
                var monitors = ws.GetConnectedMonitors();
                var config = ConfigService.Load();
                DaemonConfigReader.WriteSnapshot(config);
                WallpaperCacheGenerator.EnsureCacheForConfig(config, monitors);
                return 0;
            }
            catch (Exception ex)
            {
                ConfigService.LogError("UI.WarmCache", ex);
                return 1;
            }
        }

        // Self-test mode: --self-test <reportPath> [previewDir]
        if (args.Length >= 2 && string.Equals(args[0], "--self-test", StringComparison.OrdinalIgnoreCase))
        {
            var previewDir = args.Length >= 3 ? args[2] : null;
            return RunSelfTest(args[1], previewDir);
        }

        // Single-instance guard for Settings UI
        using var uiMutex = new Mutex(initiallyOwned: true, IpcProtocol.UiMutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(IpcProtocol.UiActivateEventName, out var activateEvt))
                {
                    using (activateEvt)
                    {
                        activateEvt.Set();
                    }
                }
            }
            catch (Exception ex)
            {
                ConfigService.LogError("UI.SignalExisting", ex);
            }
            return 0;
        }

        using var activateEvent = new EventWaitHandle(
            initialState: false,
            mode: EventResetMode.AutoReset,
            name: IpcProtocol.UiActivateEventName);

        // Ensure daemon is running when UI is opened directly
        EnsureDaemonRunning();

        var app = new System.Windows.Application
        {
            // Exit UI process completely when window closes -> 0 MB RAM, 0 MB VRAM!
            ShutdownMode = ShutdownMode.OnMainWindowClose
        };

        app.DispatcherUnhandledException += (_, e) =>
        {
            ConfigService.LogError("UI.DispatcherUnhandledException", e.Exception);
            System.Windows.MessageBox.Show(
                $"予期しないエラーが発生しました。\n\n{e.Exception.Message}\n\nログ: {ConfigService.ErrorLogPath}",
                "LiteWall エラー",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            e.Handled = true;
        };

        using var wallpaperService = new WallpaperService();
        var initialConfig = ConfigService.Load();

        void OnSaveAndApply(AppConfig updated)
        {
            ConfigService.Save(updated);
            try
            {
                ConfigService.SetAutoStart(updated.AutoStart);
            }
            catch (Exception ex)
            {
                ConfigService.LogError("UI.SetAutoStart", ex);
            }

            // Pre-generate monitor-resolution JPEG cache so explorer.exe switches fast & light
            try
            {
                var monitors = wallpaperService.GetConnectedMonitors();
                WallpaperCacheGenerator.EnsureCacheForConfig(updated, monitors);
            }
            catch (Exception ex)
            {
                ConfigService.LogError("UI.EnsureCacheForConfig", ex);
            }

            if (!IpcProtocol.SendCommand(IpcProtocol.CmdReloadConfig))
            {
                EnsureDaemonRunning();
            }
        }

        var window = new SettingsWindow(
            wallpaperService: wallpaperService,
            initialConfig: initialConfig,
            onSaveAndApply: OnSaveAndApply);

        app.MainWindow = window;

        using var eventCts = new CancellationTokenSource();
        var token = eventCts.Token;
        _ = Task.Run(() =>
        {
            var handles = new WaitHandle[] { activateEvent, token.WaitHandle };
            while (!token.IsCancellationRequested)
            {
                int idx = WaitHandle.WaitAny(handles);
                if (idx == 0)
                {
                    app.Dispatcher.BeginInvoke(() =>
                    {
                        if (window.WindowState == WindowState.Minimized)
                        {
                            window.WindowState = WindowState.Normal;
                        }
                        window.Topmost = true;
                        window.Topmost = false;
                        window.Activate();
                        window.Focus();
                        window.RefreshLiveState();
                    });
                }
                else
                {
                    break;
                }
            }
        }, token);

        window.Closed += (_, _) => eventCts.Cancel();

        return app.Run(window);
    }

    private static void EnsureDaemonRunning()
    {
        try
        {
            if (IpcProtocol.IsDaemonRunning())
            {
                return;
            }

            if (File.Exists(ConfigService.DaemonExePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = ConfigService.DaemonExePath,
                    Arguments = "--minimized",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = AppContext.BaseDirectory
                });

                for (int i = 0; i < 20; i++)
                {
                    if (IpcProtocol.IsDaemonRunning())
                    {
                        break;
                    }
                    Thread.Sleep(50);
                }
            }
        }
        catch (Exception ex)
        {
            ConfigService.LogError("UI.EnsureDaemonRunning", ex);
        }
    }

    public static void RenderPreviewToPng(
        string outputPath,
        List<MonitorInfo> monitors,
        AppConfig config,
        int initialMonitorIndex = 0)
    {
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _ = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        var window = new SettingsWindow(
            wallpaperService: null,
            initialConfig: config,
            onSaveAndApply: null,
            previewMonitors: monitors,
            isPreviewMode: true,
            initialMonitorIndex: initialMonitorIndex)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            Width = 980,
            Height = 760
        };

        window.Show();
        window.UpdateLayout();

        var root = window.Content as FrameworkElement
            ?? throw new InvalidOperationException("SettingsWindow content is not a FrameworkElement.");

        var dpi = VisualTreeHelper.GetDpi(root);
        int pixelW = Math.Max(1, (int)Math.Round(root.ActualWidth * dpi.DpiScaleX));
        int pixelH = Math.Max(1, (int)Math.Round(root.ActualHeight * dpi.DpiScaleY));

        var rtb = new RenderTargetBitmap(pixelW, pixelH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));

        using (var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            encoder.Save(fs);
        }

        window.Close();
    }

    private static int RunSelfTest(string outputPath, string? previewDir)
    {
        var sb = new StringBuilder();
        bool allPassed = true;

        void Record(string name, bool passed, string detail)
        {
            if (!passed)
            {
                allPassed = false;
            }
            sb.AppendLine($"[{(passed ? "PASS" : "FAIL")}] {name}: {detail}");
        }

        sb.AppendLine($"LiteWall v3 Self-Test @ {DateTime.Now:O}");
        sb.AppendLine($"ProcessPath: {Environment.ProcessPath}");
        sb.AppendLine($"OS: {Environment.OSVersion.VersionString}");
        sb.AppendLine();

        List<MonitorInfo> detectedMonitors = new();

        // 1. WallpaperService + DisplayConfig
        try
        {
            using var ws = new WallpaperService();
            detectedMonitors = ws.GetConnectedMonitors();
            var ok = detectedMonitors.Count > 0 && detectedMonitors.All(m => m.Bounds.Width > 0 && m.Bounds.Height > 0);
            var details = new StringBuilder($"count={detectedMonitors.Count}");
            foreach (var m in detectedMonitors)
            {
                details.Append($" | {m.Label} [{m.FriendlyName}] {m.Resolution} wp='{m.CurrentWallpaper ?? "(none)"}'");
            }
            Record("IDesktopWallpaper+DisplayConfig", ok, details.ToString());
        }
        catch (Exception ex)
        {
            Record("IDesktopWallpaper+DisplayConfig", false, $"{ex.GetType().Name}: {ex.Message}");
        }

        // 2. SHQueryUserNotificationState
        try
        {
            var state = NativeMethods.GetNotificationState();
            var isFs = NativeMethods.IsFullscreenOrLocked();
            Record("SHQueryUserNotificationState", state != null, $"state={state?.ToString() ?? "null"}, isFullscreenOrLocked={isFs}");
        }
        catch (Exception ex)
        {
            Record("SHQueryUserNotificationState", false, $"{ex.GetType().Name}: {ex.Message}");
        }

        // 3. Environment Checks
        try
        {
            var weRunning = ConfigService.IsWallpaperEngineRunning();
            var autoAccent = ConfigService.IsWindowsAutoAccentColorEnabled();
            Record("EnvironmentChecks", true, $"wallpaperEngineRunning={weRunning}, autoAccent={autoAccent}");
        }
        catch (Exception ex)
        {
            Record("EnvironmentChecks", false, $"{ex.GetType().Name}: {ex.Message}");
        }

        // 4. ConfigService Source-Gen JSON roundtrip
        var tempConfig = Path.Combine(Path.GetTempPath(), $"litewall_test_{Guid.NewGuid():N}.json");
        try
        {
            var original = new AppConfig
            {
                Position = DesktopWallpaperPosition.Fit,
                PauseOnFullscreen = true,
                AutoStart = false,
                ShareImagesAcrossMonitors = true
            };
            var m1 = original.GetOrCreateMonitor("TEST_MON_1");
            m1.Mode = MonitorMode.Static;
            m1.StaticImagePath = @"C:\dummy\static.png";

            var m2 = original.GetOrCreateMonitor("TEST_MON_2");
            m2.Mode = MonitorMode.Slideshow;
            m2.IntervalSeconds = 120;
            m2.SetOrder(PlaybackOrder.TrueRandom);
            m2.SlideshowImages.AddRange(new[] { @"C:\dummy\1.jpg", @"C:\dummy\2.webp" });

            ConfigService.Save(original, tempConfig);
            var loaded = ConfigService.Load(tempConfig);

            bool ok = loaded.Position == DesktopWallpaperPosition.Fit &&
                      loaded.PauseOnFullscreen &&
                      loaded.ShareImagesAcrossMonitors &&
                      loaded.SharedImages.Count == 3 &&
                      loaded.Monitors.Count == 2 &&
                      loaded.Monitors["test_mon_1"].Mode == MonitorMode.Static &&
                      loaded.Monitors["TEST_MON_2"].IntervalSeconds == 120 &&
                      loaded.Monitors["TEST_MON_2"].GetEffectiveOrder() == PlaybackOrder.TrueRandom &&
                      loaded.GetEffectiveSlideshowImages(loaded.Monitors["TEST_MON_2"]).Count == 3;

            Record("ConfigService.SaveLoadRoundtrip", ok, ok ? "SourceGen JSON roundtrip verified" : "Roundtrip mismatch");
        }
        catch (Exception ex)
        {
            Record("ConfigService.SaveLoadRoundtrip", false, $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tempConfig)) File.Delete(tempConfig); } catch { }
        }

        // 5. ImageDeck all 3 modes
        try
        {
            var items = new[] { "A.png", "B.png", "C.png", "D.png", "E.png" };
            var bagDeck = new ImageDeck(_ => true, new Random(42));
            bagDeck.Configure(items, PlaybackOrder.ShuffleNoRepeat);
            string? prev = null;
            int bagDupes = 0;
            bool bagCyclesValid = true;
            var cycle = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < 100; i++)
            {
                var next = bagDeck.Next();
                if (next == null) { bagCyclesValid = false; break; }
                if (prev != null && prev == next) bagDupes++;
                prev = next;
                cycle.Add(next);
                if ((i + 1) % 5 == 0)
                {
                    if (cycle.Count != 5) bagCyclesValid = false;
                    cycle.Clear();
                }
            }

            var trueDeck = new ImageDeck(_ => true, new Random(99));
            trueDeck.Configure(items, PlaybackOrder.TrueRandom);
            prev = null;
            int trueDupes = 0;
            for (int i = 0; i < 100; i++)
            {
                var next = trueDeck.Next();
                if (prev != null && prev == next) trueDupes++;
                prev = next;
            }

            var seqDeck = new ImageDeck(_ => true, new Random(7));
            seqDeck.Configure(items, PlaybackOrder.Sequential);
            var s1 = seqDeck.Next();
            var s2 = seqDeck.Next();
            seqDeck.Configure(new[] { "E.png", "B.png", "D.png", "A.png", "C.png" }, PlaybackOrder.Sequential);
            var s3 = seqDeck.Next();
            bool seqOk = s1 == "A.png" && s2 == "B.png" && s3 == "D.png";

            bool ok = bagCyclesValid && bagDupes == 0 && trueDupes == 0 && seqOk;
            Record("ImageDeck.AllPlaybackModes", ok, $"bag=(cycles={bagCyclesValid},dupes={bagDupes}), trueRandom=(dupes={trueDupes}), sequentialReorder={seqOk}");
        }
        catch (Exception ex)
        {
            Record("ImageDeck.AllPlaybackModes", false, $"{ex.GetType().Name}: {ex.Message}");
        }

        // 6. Embedded true-color 32-bit icon & brand PNG check (zero GDI+ overhead)
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var icoStream = asm.GetManifestResourceStream("LiteWall.App.ico")
                ?? throw new FileNotFoundException("Embedded LiteWall.App.ico missing");
            var icoFrame = BitmapFrame.Create(icoStream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            bool ico32Bit = icoFrame.Format == PixelFormats.Bgra32 || icoFrame.Format == PixelFormats.Pbgra32;

            using var pngStream = asm.GetManifestResourceStream("LiteWall.Brand64.png")
                ?? throw new FileNotFoundException("Embedded LiteWall.Brand64.png missing");
            var pngFrame = BitmapFrame.Create(pngStream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            bool png32Bit = pngFrame.Format == PixelFormats.Bgra32 || pngFrame.Format == PixelFormats.Pbgra32;

            bool ok = ico32Bit && png32Bit && pngFrame.PixelWidth == 64 && pngFrame.PixelHeight == 64;
            Record("UI.EmbeddedTrueColorIcons", ok, $"ico={icoFrame.Format}, brand={pngFrame.PixelWidth}x{pngFrame.PixelHeight} {pngFrame.Format}");
        }
        catch (Exception ex)
        {
            Record("UI.EmbeddedTrueColorIcons", false, $"{ex.GetType().Name}: {ex.Message}");
        }

        // 7. IPC encode/decode roundtrip + daemon query + push msg constant test
        try
        {
            var encoded = IpcProtocol.EncodeState(isPaused: true, isWaitingForFullscreenExit: true, activeSlideshowCount: 3);
            var decoded = IpcProtocol.DecodeState(encoded);
            bool constantsOk = IpcProtocol.CmdRegisterUiHwnd != IpcProtocol.MsgStateChanged &&
                               IpcProtocol.CmdRegisterUiHwnd != IpcProtocol.CmdReloadConfig;
            bool codecOk = decoded.IsRunning && decoded.IsPaused && decoded.IsWaitingForFullscreenExit && decoded.ActiveSlideshowCount == 3 && constantsOk;
            var liveState = IpcProtocol.QueryState();
            Record("IPC.CodecAndDaemonQuery", codecOk, $"codec={codecOk}, pushConsts={constantsOk}, daemonRunning={liveState.IsRunning}, paused={liveState.IsPaused}, activeSlideshows={liveState.ActiveSlideshowCount}");
        }
        catch (Exception ex)
        {
            Record("IPC.CodecAndDaemonQuery", false, $"{ex.GetType().Name}: {ex.Message}");
        }

        // 8. WallpaperCacheGenerator & reverse-lookup test
        try
        {
            var realConfig = ConfigService.Load();
            DaemonConfigReader.WriteSnapshot(realConfig);
            var sw = Stopwatch.StartNew();
            var (gen, skip, pruned, fail) = WallpaperCacheGenerator.EnsureCacheForConfig(realConfig, detectedMonitors);
            sw.Stop();

            bool reverseOk = true;
            var sampleSrc = realConfig.SharedImages.FirstOrDefault(File.Exists);
            if (sampleSrc != null && detectedMonitors.Count > 0)
            {
                var mon = detectedMonitors[0];
                var resolved = WallpaperCacheIndex.ResolveForApply(sampleSrc, mon.Bounds.Width, mon.Bounds.Height, out bool usedCache);
                var back = WallpaperCacheIndex.ResolveOriginalPath(resolved);
                reverseOk = usedCache && string.Equals(back, sampleSrc, StringComparison.OrdinalIgnoreCase);
            }

            long cacheBytes = 0;
            int cacheFiles = 0;
            if (Directory.Exists(WallpaperCacheIndex.CacheDirectory))
            {
                foreach (var f in Directory.EnumerateFiles(WallpaperCacheIndex.CacheDirectory))
                {
                    cacheBytes += new FileInfo(f).Length;
                    cacheFiles++;
                }
            }

            bool ok = fail == 0 && reverseOk;
            Record("Perf.WallpaperCache", ok, $"gen={gen}, skip={skip}, pruned={pruned}, fail={fail}, reverseOk={reverseOk}, files={cacheFiles}, sizeMB={cacheBytes / 1048576.0:F2}, elapsed={sw.ElapsedMilliseconds}ms");
        }
        catch (Exception ex)
        {
            Record("Perf.WallpaperCache", false, $"{ex.GetType().Name}: {ex.Message}");
        }

        // 9. WPF SettingsWindow render & warm check
        try
        {
            var realConfig = ConfigService.Load();
            _ = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

            var win = new SettingsWindow(
                wallpaperService: null,
                initialConfig: realConfig,
                onSaveAndApply: null,
                previewMonitors: detectedMonitors,
                isPreviewMode: true,
                initialMonitorIndex: 0)
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000
            };

            var sw = Stopwatch.StartNew();
            win.Show();
            win.UpdateLayout();
            sw.Stop();

            bool winIcon32Bit = win.Icon is BitmapSource bs &&
                (bs.Format == PixelFormats.Bgra32 || bs.Format == PixelFormats.Pbgra32);

            win.Close();

            if (!string.IsNullOrWhiteSpace(previewDir))
            {
                Directory.CreateDirectory(previewDir);
                RenderPreviewToPng(Path.Combine(previewDir, "ui_preview.png"), detectedMonitors, realConfig, initialMonitorIndex: 0);
            }

            bool ok = winIcon32Bit;
            Record("UI.WpfWindowOpenAndIcon", ok, $"open={sw.ElapsedMilliseconds}ms, winIcon32Bit={winIcon32Bit}");
        }
        catch (Exception ex)
        {
            Record("UI.WpfWindowOpenAndIcon", false, $"{ex.GetType().Name}: {ex.Message}");
        }

        // 10. Thumbnail 20-batch cache benchmark
        try
        {
            var realConfig = ConfigService.Load();
            var existingImages = realConfig.SharedImages
                .Concat(realConfig.Monitors.Values.SelectMany(m => m.SlideshowImages))
                .Where(File.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (existingImages.Count == 0)
            {
                Record("Perf.Thumbnail20Batch", true, "skipped (no configured images)");
            }
            else
            {
                var batch20 = new List<string>(20);
                for (int i = 0; i < 20; i++)
                {
                    batch20.Add(existingImages[i % existingImages.Count]);
                }

                WicThumbnailLoader.ClearMemoryCache();
                var swCold = Stopwatch.StartNew();
                int coldCount = 0;
                WicThumbnailLoader.LoadBatchParallelAsync(
                    batch20,
                    220,
                    (_, _) => Interlocked.Increment(ref coldCount)).GetAwaiter().GetResult();
                swCold.Stop();

                WicThumbnailLoader.ClearMemoryCache();
                var swDisk = Stopwatch.StartNew();
                int diskCount = 0;
                WicThumbnailLoader.LoadBatchParallelAsync(
                    batch20,
                    220,
                    (_, _) => Interlocked.Increment(ref diskCount)).GetAwaiter().GetResult();
                swDisk.Stop();

                var swMem = Stopwatch.StartNew();
                int memHits = 0;
                foreach (var p in batch20)
                {
                    if (WicThumbnailLoader.TryGetMemoryCached(p, 220, out _))
                    {
                        memHits++;
                    }
                }
                swMem.Stop();

                bool ok = diskCount == 20 && memHits == 20 && swDisk.ElapsedMilliseconds < 500;
                Record("Perf.Thumbnail20Batch", ok, $"unique={existingImages.Count}, pass1={swCold.ElapsedMilliseconds}ms, diskCache={swDisk.ElapsedMilliseconds}ms, memCache={swMem.ElapsedMilliseconds}ms");
            }
        }
        catch (Exception ex)
        {
            Record("Perf.Thumbnail20Batch", false, $"{ex.GetType().Name}: {ex.Message}");
        }

        sb.AppendLine();
        sb.AppendLine($"OVERALL: {(allPassed ? "PASS" : "FAIL")}");

        try
        {
            var dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(outputPath, sb.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // Ignore
        }

        return allPassed ? 0 : 1;
    }
}
