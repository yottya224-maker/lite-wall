using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteWall.Models;
using LiteWall.Services;

namespace LiteWall.UI.Wpf;

internal static class WallpaperCacheGenerator
{
    public static (int Generated, int Skipped, int Pruned, int Failed) EnsureCacheForConfig(
        AppConfig config,
        IReadOnlyList<MonitorInfo> monitors,
        CancellationToken ct = default)
    {
        var jobs = new Dictionary<string, (string SourcePath, int TargetW, int TargetH)>(StringComparer.OrdinalIgnoreCase);

        foreach (var monitor in monitors)
        {
            if (!config.Monitors.TryGetValue(monitor.DevicePath, out var mc))
            {
                continue;
            }

            int tw = Math.Clamp(monitor.Bounds.Width, 640, WallpaperCacheIndex.DefaultMaxWidth);
            int th = Math.Clamp(monitor.Bounds.Height, 360, WallpaperCacheIndex.DefaultMaxHeight);

            if (mc.Mode == MonitorMode.Static &&
                !string.IsNullOrWhiteSpace(mc.StaticImagePath) &&
                File.Exists(mc.StaticImagePath))
            {
                var cachePath = WallpaperCacheIndex.BuildCacheFilePath(mc.StaticImagePath, tw, th);
                if (cachePath != null)
                {
                    jobs[cachePath] = (mc.StaticImagePath, tw, th);
                }
            }
            else if (mc.Mode == MonitorMode.Slideshow)
            {
                foreach (var img in config.GetEffectiveSlideshowImages(mc))
                {
                    if (!string.IsNullOrWhiteSpace(img) && File.Exists(img))
                    {
                        var cachePath = WallpaperCacheIndex.BuildCacheFilePath(img, tw, th);
                        if (cachePath != null)
                        {
                            jobs[cachePath] = (img, tw, th);
                        }
                    }
                }
            }
        }

        Directory.CreateDirectory(WallpaperCacheIndex.CacheDirectory);

        var reverseMap = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var toGenerate = new List<(string CachePath, string SourcePath, int TargetW, int TargetH)>();
        int skipped = 0;

        foreach (var kv in jobs)
        {
            reverseMap[Path.GetFileName(kv.Key)] = kv.Value.SourcePath;
            if (File.Exists(kv.Key))
            {
                skipped++;
            }
            else
            {
                toGenerate.Add((kv.Key, kv.Value.SourcePath, kv.Value.TargetW, kv.Value.TargetH));
            }
        }

        int generated = 0;
        int failed = 0;

        if (toGenerate.Count > 0)
        {
            var opts = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 6),
                CancellationToken = ct
            };

            Parallel.ForEach(toGenerate, opts, job =>
            {
                if (GenerateSingle(job.SourcePath, job.CachePath, job.TargetW, job.TargetH))
                {
                    Interlocked.Increment(ref generated);
                }
                else
                {
                    Interlocked.Increment(ref failed);
                }
            });
        }

        // Prune unused cache files so disk footprint stays minimal
        int pruned = 0;
        var activeFileNames = new HashSet<string>(
            jobs.Keys.Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n))!,
            StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var file in Directory.EnumerateFiles(WallpaperCacheIndex.CacheDirectory, "*.jpg", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (!activeFileNames.Contains(name))
                {
                    try
                    {
                        File.Delete(file);
                        pruned++;
                    }
                    catch
                    {
                        // Ignore locked file currently displayed by explorer
                    }
                }
            }
        }
        catch
        {
            // Non-fatal
        }

        try
        {
            WallpaperCacheIndex.SaveReverseMap(new Dictionary<string, string>(reverseMap, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            ConfigService.LogError("WallpaperCacheGenerator.SaveReverseMap", ex);
        }

        return (generated, skipped, pruned, failed);
    }

    private static bool GenerateSingle(string sourcePath, string destPath, int targetW, int targetH)
    {
        try
        {
            using var fs = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            var decoder = BitmapDecoder.Create(
                fs,
                BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.OnLoad);

            if (decoder.Frames.Count == 0)
            {
                return false;
            }

            BitmapSource frame = decoder.Frames[0];
            int srcW = frame.PixelWidth;
            int srcH = frame.PixelHeight;
            if (srcW <= 0 || srcH <= 0)
            {
                return false;
            }

            // Cover-fit scale down to monitor resolution (never upscale)
            double scaleX = (double)targetW / srcW;
            double scaleY = (double)targetH / srcH;
            double scale = Math.Max(scaleX, scaleY);

            BitmapSource output = frame;
            if (scale < 0.999)
            {
                var transformed = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
                transformed.Freeze();
                output = transformed;

                // Center-crop if aspect ratio differs slightly so explorer never has to resize/crop
                int cropW = Math.Min(output.PixelWidth, targetW);
                int cropH = Math.Min(output.PixelHeight, targetH);
                if (output.PixelWidth > cropW || output.PixelHeight > cropH)
                {
                    int x = Math.Max(0, (output.PixelWidth - cropW) / 2);
                    int y = Math.Max(0, (output.PixelHeight - cropH) / 2);
                    var cropped = new CroppedBitmap(output, new Int32Rect(x, y, cropW, cropH));
                    cropped.Freeze();
                    output = cropped;
                }
            }

            // Convert to opaque BGR32 so JPEG encoder avoids alpha surprises
            if (output.Format != PixelFormats.Bgr32 && output.Format != PixelFormats.Bgr24)
            {
                var converted = new FormatConvertedBitmap(output, PixelFormats.Bgr24, null, 0);
                converted.Freeze();
                output = converted;
            }

            var tempPath = $"{destPath}.{Guid.NewGuid():N}.tmp";
            var encoder = new JpegBitmapEncoder
            {
                QualityLevel = WallpaperCacheIndex.JpegQuality
            };
            encoder.Frames.Add(BitmapFrame.Create(output));

            using (var outFs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                encoder.Save(outFs);
            }

            File.Move(tempPath, destPath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            ConfigService.LogError($"WallpaperCacheGenerator.GenerateSingle({sourcePath})", ex);
            return false;
        }
    }
}
