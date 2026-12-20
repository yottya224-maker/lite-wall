using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using LiteWall.Models;
using Microsoft.Win32;

namespace LiteWall.Services;

public static class ConfigService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "LiteWall";
    private const string DesktopKeyPath = @"Control Panel\Desktop";
    private const string AutoColorizationValueName = "AutoColorization";

    private static readonly object LogLock = new();

    public static readonly HashSet<string> SupportedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".jfif", ".tif", ".tiff", ".webp"
    };

    public static string AppDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LiteWall");

    public static string DefaultConfigPath => Path.Combine(AppDataDirectory, "config.json");

    public static string ErrorLogPath => Path.Combine(AppDataDirectory, "error.log");

    public static string DaemonExePath => Path.Combine(AppContext.BaseDirectory, "LiteWall.exe");

    public static string UiExePath => Path.Combine(AppContext.BaseDirectory, "LiteWall.UI.exe");

    public static AppConfig Load(string? customPath = null)
    {
        var path = customPath ?? DefaultConfigPath;
        try
        {
            if (!File.Exists(path))
            {
                return new AppConfig
                {
                    AutoStart = IsAutoStartEnabled()
                };
            }

            var json = File.ReadAllText(path);
            var config = JsonSerializer.Deserialize(json, AppConfigJsonContext.Default.AppConfig) ?? new AppConfig();
            config.SharedImages ??= new List<string>();
            config.Monitors = new Dictionary<string, MonitorConfig>(
                config.Monitors ?? new Dictionary<string, MonitorConfig>(),
                StringComparer.OrdinalIgnoreCase);
            foreach (var kv in config.Monitors)
            {
                kv.Value.MonitorDevicePath = kv.Key;
                kv.Value.SlideshowImages ??= new List<string>();
                kv.Value.IntervalSeconds = kv.Value.GetClampedIntervalSeconds();
            }

            // Seamless migration from per-monitor lists into shared library
            if (config.ShareImagesAcrossMonitors && config.SharedImages.Count == 0)
            {
                config.MergeAllMonitorImagesIntoShared();
            }

            return config;
        }
        catch (Exception ex)
        {
            LogError("ConfigService.Load", ex);
            return new AppConfig();
        }
    }

    public static void Save(AppConfig config, string? customPath = null)
    {
        var path = customPath ?? DefaultConfigPath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(config, AppConfigJsonContext.Default.AppConfig);
        File.WriteAllText(tempPath, json, new UTF8Encoding(false));
        File.Move(tempPath, path, overwrite: true);

        if (customPath == null)
        {
            DaemonConfigReader.WriteSnapshot(config);
        }
    }

    public static void LogError(string context, Exception ex)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(AppDataDirectory);
                var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {context}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}";
                File.AppendAllText(ErrorLogPath, entry, new UTF8Encoding(false));
            }
        }
        catch
        {
            // Never throw inside error logger
        }
    }

    public static bool IsSupportedImage(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var ext = Path.GetExtension(path);
        return SupportedImageExtensions.Contains(ext);
    }

    public static List<string> EnumerateImagesInFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return new List<string>();
        }

        try
        {
            return Directory.EnumerateFiles(folderPath, "*.*", SearchOption.TopDirectoryOnly)
                .Where(IsSupportedImage)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(RunValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static void SetAutoStart(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

        if (enabled)
        {
            // Always point autostart at the ultra-light daemon executable, never LiteWall.UI.exe
            var exePath = File.Exists(DaemonExePath) ? DaemonExePath : Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                key.SetValue(RunValueName, $"\"{exePath}\" --minimized", RegistryValueKind.String);
            }
        }
        else
        {
            key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
    }

    public static bool IsWindowsAutoAccentColorEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(DesktopKeyPath, writable: false);
            var raw = key?.GetValue(AutoColorizationValueName);
            return raw is int intVal ? intVal == 1 : int.TryParse(raw?.ToString(), out var parsed) && parsed == 1;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsWallpaperEngineRunning()
    {
        try
        {
            var procs32 = Process.GetProcessesByName("wallpaper32");
            bool found32 = procs32.Length > 0;
            foreach (var p in procs32) p.Dispose();
            if (found32)
            {
                return true;
            }

            var procs64 = Process.GetProcessesByName("wallpaper64");
            bool found64 = procs64.Length > 0;
            foreach (var p in procs64) p.Dispose();
            return found64;
        }
        catch
        {
            return false;
        }
    }
}
