using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using LiteWall.Services;

namespace LiteWall.UI.Wpf;

internal static class WicThumbnailLoader
{
    private const int MaxMemoryEntries = 300;
    private const int DefaultMaxDiskFiles = 500;
    private const int DiskJpegQuality = 85;

    private static readonly ConcurrentDictionary<string, BitmapSource> MemoryCache = new(StringComparer.Ordinal);
    private static readonly string DiskCacheDir = Path.Combine(ConfigService.AppDataDirectory, "thumbcache");

    public static void ClearMemoryCache() => MemoryCache.Clear();

    public static bool TryGetMemoryCached(string? path, int decodeWidth, out BitmapSource? bitmap)
    {
        bitmap = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var key = BuildCacheKey(path, decodeWidth);
        if (key != null && MemoryCache.TryGetValue(key, out var cached))
        {
            bitmap = cached;
            return true;
        }

        return false;
    }

    public static Task<BitmapSource?> LoadThumbnailAsync(
        string? path,
        int decodeWidth = 220,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Task.FromResult<BitmapSource?>(null);
        }

        return Task.Run(() => LoadThumbnailSync(path, decodeWidth, ct), ct);
    }

    public static Task LoadBatchParallelAsync(
        IReadOnlyList<string> paths,
        int decodeWidth,
        Action<string, BitmapSource> onLoaded,
        CancellationToken ct = default)
    {
        if (paths.Count == 0)
        {
            return Task.CompletedTask;
        }

        var maxDegree = Math.Clamp(Environment.ProcessorCount, 4, 8);
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegree,
            CancellationToken = ct
        };

        return Parallel.ForEachAsync(paths, options, (path, token) =>
        {
            if (token.IsCancellationRequested)
            {
                return ValueTask.CompletedTask;
            }

            var bmp = LoadThumbnailSync(path, decodeWidth, token);
            if (bmp != null && !token.IsCancellationRequested)
            {
                onLoaded(path, bmp);
            }

            return ValueTask.CompletedTask;
        });
    }

    public static BitmapSource? LoadThumbnailSync(
        string? path,
        int decodeWidth = 220,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path) || ct.IsCancellationRequested)
        {
            return null;
        }

        try
        {
            var key = BuildCacheKey(path, decodeWidth);
            if (key == null)
            {
                return null;
            }

            // Tier 1: In-memory cache (0 disk I/O, <0.05ms)
            if (MemoryCache.TryGetValue(key, out var memHit))
            {
                return memHit;
            }

            // Tier 2: Persistent compact JPEG disk cache (~1ms per image)
            var diskPath = GetDiskCachePath(key);
            if (File.Exists(diskPath))
            {
                var diskBmp = DecodeFromFile(diskPath, decodeWidth: 0, ct);
                if (diskBmp != null)
                {
                    StoreInMemory(key, diskBmp);
                    return diskBmp;
                }
            }

            // Cache miss: decode original image via WIC resized to decodeWidth
            var originalBmp = DecodeFromFile(path, Math.Max(32, decodeWidth), ct);
            if (originalBmp == null)
            {
                return null;
            }

            StoreInMemory(key, originalBmp);

            // Persist compact JPEG thumbnail asynchronously so future app opens are instant
            SaveToDiskCache(diskPath, originalBmp);
            return originalBmp;
        }
        catch
        {
            return null;
        }
    }

    public static void PruneDiskCacheAsync(int maxFiles = DefaultMaxDiskFiles)
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(DiskCacheDir))
                {
                    return;
                }

                var files = new DirectoryInfo(DiskCacheDir)
                    .EnumerateFiles("*.jpg", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .ToList();

                if (files.Count <= maxFiles)
                {
                    return;
                }

                foreach (var old in files.Skip(maxFiles))
                {
                    try
                    {
                        old.Delete();
                    }
                    catch
                    {
                        // Ignore locked files
                    }
                }
            }
            catch
            {
                // Non-fatal
            }
        });
    }

    private static string? BuildCacheKey(string path, int decodeWidth)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            return $"{info.FullName.ToUpperInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{decodeWidth}";
        }
        catch
        {
            return null;
        }
    }

    private static string GetDiskCachePath(string cacheKey)
    {
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(cacheKey));
        var hex = Convert.ToHexString(hashBytes).ToLowerInvariant()[..24];
        return Path.Combine(DiskCacheDir, hex + ".jpg");
    }

    private static void StoreInMemory(string key, BitmapSource bitmap)
    {
        if (MemoryCache.Count >= MaxMemoryEntries)
        {
            MemoryCache.Clear();
        }

        MemoryCache[key] = bitmap;
    }

    private static BitmapSource? DecodeFromFile(string path, int decodeWidth, CancellationToken ct)
    {
        try
        {
            if (ct.IsCancellationRequested)
            {
                return null;
            }

            using var fs = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            if (ct.IsCancellationRequested)
            {
                return null;
            }

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodeWidth > 0)
            {
                bitmap.DecodePixelWidth = decodeWidth;
            }
            bitmap.StreamSource = fs;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static void SaveToDiskCache(string diskPath, BitmapSource bitmap)
    {
        try
        {
            Directory.CreateDirectory(DiskCacheDir);
            var tempPath = $"{diskPath}.{Guid.NewGuid():N}.tmp";

            var encoder = new JpegBitmapEncoder { QualityLevel = DiskJpegQuality };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                encoder.Save(fs);
            }

            File.Move(tempPath, diskPath, overwrite: true);
        }
        catch
        {
            // Non-fatal; never fail thumbnail display if disk cache write fails
        }
    }
}
