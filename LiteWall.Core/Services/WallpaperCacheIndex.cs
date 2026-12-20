using System.IO;
using System.Text;
using LiteWall.Models;

namespace LiteWall.Services;

public static class WallpaperCacheIndex
{
    public const int JpegQuality = 90;
    public const int DefaultMaxWidth = 2560;
    public const int DefaultMaxHeight = 1440;

    private static readonly object IndexLock = new();
    private static Dictionary<string, string>? _cachedReverseMap;
    private static long _lastIndexTicks = -1;

    public static string CacheDirectory => Path.Combine(ConfigService.AppDataDirectory, "wpcache");
    public static string IndexPath => Path.Combine(CacheDirectory, "index.tsv");

    public static string? BuildCacheFilePath(string sourcePath, int targetWidth, int targetHeight)
    {
        try
        {
            var info = new FileInfo(sourcePath);
            if (!info.Exists)
            {
                return null;
            }

            int w = Math.Max(64, targetWidth);
            int h = Math.Max(64, targetHeight);
            var key = $"v2|{info.FullName.ToUpperInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{w}x{h}|q{JpegQuality}";
            var hex = ComputeFastHashHex(key);
            return Path.Combine(CacheDirectory, hex + ".jpg");
        }
        catch
        {
            return null;
        }
    }

    // Zero-dependency 128-bit FNV-1a hash (avoids loading System.Security.Cryptography.dll ~2MB in daemon)
    private static string ComputeFastHashHex(string input)
    {
        const ulong offset1 = 14695981039346656037UL;
        const ulong prime1 = 1099511628211UL;
        const ulong offset2 = 1099511628211UL ^ 0x9E3779B97F4A7C15UL;
        const ulong prime2 = 1099511628211UL + 2UL;

        ulong h1 = offset1;
        ulong h2 = offset2;
        foreach (char c in input)
        {
            h1 ^= c;
            h1 *= prime1;
            h2 ^= (ulong)c * 0xBF58476D1CE4E5B9UL;
            h2 *= prime2;
        }

        h1 ^= (ulong)input.Length;
        h1 *= prime1;
        h2 ^= h1 >> 31;
        h2 *= prime2;

        return $"{h1:x16}{h2:x16}"[..24];
    }

    public static string ResolveForApply(string sourcePath, int targetWidth, int targetHeight, out bool usedCache)
    {
        usedCache = false;
        var cachePath = BuildCacheFilePath(sourcePath, targetWidth, targetHeight);
        if (cachePath != null && File.Exists(cachePath))
        {
            usedCache = true;
            return cachePath;
        }

        return sourcePath;
    }

    public static bool HasValidCache(string sourcePath, int targetWidth, int targetHeight)
    {
        var cachePath = BuildCacheFilePath(sourcePath, targetWidth, targetHeight);
        return cachePath != null && File.Exists(cachePath);
    }

    public static bool HasAnyMissingCache(AppConfig config, IReadOnlyList<MonitorInfo> monitors)
    {
        foreach (var monitor in monitors)
        {
            if (!config.Monitors.TryGetValue(monitor.DevicePath, out var mc))
            {
                continue;
            }

            if (mc.Mode == MonitorMode.Static &&
                !string.IsNullOrWhiteSpace(mc.StaticImagePath) &&
                File.Exists(mc.StaticImagePath))
            {
                if (!HasValidCache(mc.StaticImagePath, monitor.Bounds.Width, monitor.Bounds.Height))
                {
                    return true;
                }
            }
            else if (mc.Mode == MonitorMode.Slideshow)
            {
                foreach (var img in config.GetEffectiveSlideshowImages(mc))
                {
                    if (!string.IsNullOrWhiteSpace(img) &&
                        File.Exists(img) &&
                        !HasValidCache(img, monitor.Bounds.Width, monitor.Bounds.Height))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public static string? ResolveOriginalPath(string? appliedPath)
    {
        if (string.IsNullOrWhiteSpace(appliedPath))
        {
            return appliedPath;
        }

        if (!IsInsideCacheDirectory(appliedPath))
        {
            return appliedPath;
        }

        var map = LoadReverseMap();
        var fileName = Path.GetFileName(appliedPath);
        if (map.TryGetValue(fileName, out var original))
        {
            return original;
        }

        return appliedPath;
    }

    public static bool IsInsideCacheDirectory(string path)
    {
        try
        {
            var fullCache = Path.GetFullPath(CacheDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var fullPath = Path.GetFullPath(path);
            return fullPath.StartsWith(fullCache, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static void SaveReverseMap(Dictionary<string, string> fileNameToOriginalPath)
    {
        lock (IndexLock)
        {
            Directory.CreateDirectory(CacheDirectory);
            var sb = new StringBuilder(fileNameToOriginalPath.Count * 80);
            foreach (var kv in fileNameToOriginalPath)
            {
                sb.Append(kv.Key).Append('\t').Append(kv.Value).Append('\n');
            }
            var temp = $"{IndexPath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(false));
            File.Move(temp, IndexPath, overwrite: true);

            _cachedReverseMap = new Dictionary<string, string>(fileNameToOriginalPath, StringComparer.OrdinalIgnoreCase);
            _lastIndexTicks = File.GetLastWriteTimeUtc(IndexPath).Ticks;
        }
    }

    public static Dictionary<string, string> LoadReverseMap()
    {
        lock (IndexLock)
        {
            try
            {
                if (!File.Exists(IndexPath))
                {
                    _cachedReverseMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    _lastIndexTicks = -1;
                    return _cachedReverseMap;
                }

                var ticks = File.GetLastWriteTimeUtc(IndexPath).Ticks;
                if (_cachedReverseMap != null && ticks == _lastIndexTicks)
                {
                    return _cachedReverseMap;
                }

                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in File.ReadAllLines(IndexPath, Encoding.UTF8))
                {
                    int tab = line.IndexOf('\t');
                    if (tab > 0 && tab + 1 < line.Length)
                    {
                        map[line[..tab]] = line[(tab + 1)..];
                    }
                }
                _cachedReverseMap = map;
                _lastIndexTicks = ticks;
                return _cachedReverseMap;
            }
            catch
            {
                return _cachedReverseMap ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }
    }
}
