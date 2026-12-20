using System.Text.Json;
using System.Text.Json.Serialization;
using LiteWall.Interop;

namespace LiteWall.Models;

public enum MonitorMode
{
    None = 0,
    Static = 1,
    Slideshow = 2
}

public enum PlaybackOrder
{
    ShuffleNoRepeat = 0,
    TrueRandom = 1,
    Sequential = 2
}

public sealed class MonitorConfig
{
    public const int MinIntervalSeconds = 5;
    public const int MaxIntervalSeconds = 86400;

    public string MonitorDevicePath { get; set; } = string.Empty;
    [JsonConverter(typeof(JsonStringEnumConverter<MonitorMode>))]
    public MonitorMode Mode { get; set; } = MonitorMode.None;
    public string? StaticImagePath { get; set; }
    public List<string> SlideshowImages { get; set; } = new();
    public int IntervalSeconds { get; set; } = 60;
    public bool Shuffle { get; set; } = true;
    [JsonConverter(typeof(JsonStringEnumConverter<PlaybackOrder>))]
    public PlaybackOrder? Order { get; set; }

    public int GetClampedIntervalSeconds()
        => Math.Clamp(IntervalSeconds, MinIntervalSeconds, MaxIntervalSeconds);

    public PlaybackOrder GetEffectiveOrder()
        => Order ?? (Shuffle ? PlaybackOrder.ShuffleNoRepeat : PlaybackOrder.Sequential);

    public void SetOrder(PlaybackOrder order)
    {
        Order = order;
        Shuffle = order != PlaybackOrder.Sequential;
    }
}

public sealed class AppConfig
{
    [JsonConverter(typeof(JsonStringEnumConverter<DesktopWallpaperPosition>))]
    public DesktopWallpaperPosition Position { get; set; } = DesktopWallpaperPosition.Fill;
    public bool PauseOnFullscreen { get; set; } = true;
    public bool AutoStart { get; set; } = false;
    public bool ShareImagesAcrossMonitors { get; set; } = true;
    public List<string> SharedImages { get; set; } = new();
    public Dictionary<string, MonitorConfig> Monitors { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public MonitorConfig GetOrCreateMonitor(string devicePath)
    {
        if (!Monitors.TryGetValue(devicePath, out var config))
        {
            config = new MonitorConfig
            {
                MonitorDevicePath = devicePath,
                Mode = MonitorMode.None,
                IntervalSeconds = 60,
                Shuffle = true,
                Order = PlaybackOrder.ShuffleNoRepeat
            };
            Monitors[devicePath] = config;
        }
        else if (string.IsNullOrEmpty(config.MonitorDevicePath))
        {
            config.MonitorDevicePath = devicePath;
        }

        return config;
    }

    public List<string> GetEffectiveSlideshowImages(MonitorConfig mc)
        => ShareImagesAcrossMonitors ? SharedImages : mc.SlideshowImages;

    public void MergeAllMonitorImagesIntoShared()
    {
        SharedImages ??= new List<string>();
        var seen = new HashSet<string>(SharedImages, StringComparer.OrdinalIgnoreCase);

        foreach (var mc in Monitors.Values)
        {
            if (mc.SlideshowImages != null)
            {
                foreach (var img in mc.SlideshowImages)
                {
                    if (!string.IsNullOrWhiteSpace(img) && seen.Add(img))
                    {
                        SharedImages.Add(img);
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(mc.StaticImagePath) && seen.Add(mc.StaticImagePath))
            {
                SharedImages.Add(mc.StaticImagePath);
            }
        }
    }

    public void SeedSeparateListsFromSharedIfEmpty()
    {
        if (SharedImages == null || SharedImages.Count == 0)
        {
            return;
        }

        foreach (var mc in Monitors.Values)
        {
            mc.SlideshowImages ??= new List<string>();
            if (mc.SlideshowImages.Count == 0)
            {
                mc.SlideshowImages.AddRange(SharedImages);
            }
        }
    }

    public AppConfig Clone()
    {
        var json = JsonSerializer.Serialize(this, AppConfigJsonContext.Compact.AppConfig);
        var cloned = JsonSerializer.Deserialize(json, AppConfigJsonContext.Compact.AppConfig) ?? new AppConfig();
        cloned.SharedImages ??= new List<string>();
        cloned.Monitors = new Dictionary<string, MonitorConfig>(
            cloned.Monitors ?? new Dictionary<string, MonitorConfig>(),
            StringComparer.OrdinalIgnoreCase);
        return cloned;
    }
}
