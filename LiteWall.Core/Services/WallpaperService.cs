using System.IO;
using System.Runtime.InteropServices;
using LiteWall.Interop;

namespace LiteWall.Services;

public sealed record MonitorInfo(
    string DevicePath,
    int DisplayNumber,
    Rect Bounds,
    bool IsPrimary,
    string? CurrentWallpaper,
    string FriendlyName)
{
    public string Label => IsPrimary ? $"モニター {DisplayNumber} (メイン)" : $"モニター {DisplayNumber} (サブ)";
    public string ShortLabel => $"モニター {DisplayNumber}";
    public string RoleBadge => IsPrimary ? "メイン" : "サブ";
    public string Resolution => $"{Bounds.Width}×{Bounds.Height}";
    public string Subtitle => !string.IsNullOrWhiteSpace(FriendlyName)
        ? $"{FriendlyName} · {Bounds.Width}×{Bounds.Height}"
        : $"{Bounds.Width}×{Bounds.Height}";
}

public sealed class WallpaperService : IDisposable
{
    private readonly bool _releaseAfterUse;
    private readonly bool _useDisposableStaThread;
    private IDesktopWallpaper? _wallpaper;
    private bool _disposed;

    public WallpaperService(bool releaseAfterUse = false, bool useDisposableStaThread = false)
    {
        _releaseAfterUse = releaseAfterUse;
        _useDisposableStaThread = useDisposableStaThread;
    }

    private IDesktopWallpaper EnsureInstance()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _wallpaper ??= DesktopWallpaperFactory.Create();
        return _wallpaper;
    }

    private void ResetInstance()
    {
        if (_wallpaper != null)
        {
            try
            {
                Marshal.ReleaseComObject(_wallpaper);
            }
            catch
            {
                // Ignore COM release errors after explorer restart
            }

            _wallpaper = null;
        }
    }

    private T RunOnStaThread<T>(Func<IDesktopWallpaper, T> action)
    {
        T result = default!;
        Exception? captured = null;

        var thread = new Thread(() =>
        {
            IDesktopWallpaper? wp = null;
            try
            {
                wp = DesktopWallpaperFactory.Create();
                result = action(wp);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                if (wp != null)
                {
                    try { Marshal.ReleaseComObject(wp); } catch { }
                }
            }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured != null)
        {
            throw captured;
        }

        return result;
    }

    private T ExecuteWithRetry<T>(Func<IDesktopWallpaper, T> action)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_useDisposableStaThread)
        {
            return RunOnStaThread(action);
        }

        try
        {
            var res = action(EnsureInstance());
            if (_releaseAfterUse)
            {
                ResetInstance();
            }
            return res;
        }
        catch (COMException)
        {
            ResetInstance();
            var res = action(EnsureInstance());
            if (_releaseAfterUse)
            {
                ResetInstance();
            }
            return res;
        }
    }

    private void ExecuteWithRetry(Action<IDesktopWallpaper> action)
    {
        _ = ExecuteWithRetry<int>(wp =>
        {
            action(wp);
            return 0;
        });
    }

    public List<MonitorInfo> GetConnectedMonitors(bool includeFriendlyNames = true, bool resolveOriginalPath = true)
    {
        Dictionary<string, string>? friendlyNames = includeFriendlyNames
            ? DisplayConfigNative.GetMonitorFriendlyNamesByDevicePath()
            : null;

        return ExecuteWithRetry(wp =>
        {
            var rawMonitors = new List<(string DevicePath, Rect Bounds, bool IsPrimary, string? CurrentWallpaper, string FriendlyName)>();
            var count = wp.GetMonitorDevicePathCount();

            for (uint i = 0; i < count; i++)
            {
                string devicePath;
                try
                {
                    devicePath = wp.GetMonitorDevicePathAt(i);
                }
                catch (COMException)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(devicePath))
                {
                    continue;
                }

                var hr = wp.GetMonitorRECT(devicePath, out var rect);
                if (hr != 0 || rect.Width <= 0 || rect.Height <= 0)
                {
                    continue;
                }

                string? currentWallpaper = null;
                try
                {
                    var current = wp.GetWallpaper(devicePath);
                    if (!string.IsNullOrWhiteSpace(current))
                    {
                        currentWallpaper = resolveOriginalPath
                            ? WallpaperCacheIndex.ResolveOriginalPath(current)
                            : current;
                    }
                }
                catch
                {
                    // Empty/unset wallpaper or solid color can throw; safely ignore
                }

                var isPrimary = rect.Left == 0 && rect.Top == 0;
                var friendlyName = friendlyNames != null
                    ? ResolveFriendlyName(devicePath, friendlyNames)
                    : string.Empty;
                rawMonitors.Add((devicePath, rect, isPrimary, currentWallpaper, friendlyName));
            }

            rawMonitors.Sort(static (a, b) =>
            {
                int cmp = b.IsPrimary.CompareTo(a.IsPrimary);
                if (cmp != 0) return cmp;
                cmp = a.Bounds.Left.CompareTo(b.Bounds.Left);
                if (cmp != 0) return cmp;
                cmp = a.Bounds.Top.CompareTo(b.Bounds.Top);
                if (cmp != 0) return cmp;
                return StringComparer.OrdinalIgnoreCase.Compare(a.DevicePath, b.DevicePath);
            });

            var result = new List<MonitorInfo>(rawMonitors.Count);
            for (int i = 0; i < rawMonitors.Count; i++)
            {
                var m = rawMonitors[i];
                result.Add(new MonitorInfo(
                    m.DevicePath,
                    i + 1,
                    m.Bounds,
                    m.IsPrimary,
                    m.CurrentWallpaper,
                    m.FriendlyName));
            }

            return result;
        });
    }

    private static string ResolveFriendlyName(string devicePath, Dictionary<string, string> friendlyNames)
    {
        if (friendlyNames.Count == 0)
        {
            return string.Empty;
        }

        if (friendlyNames.TryGetValue(devicePath, out var exact))
        {
            return exact;
        }

        var guidIdx = devicePath.IndexOf("#{", StringComparison.Ordinal);
        var prefix = guidIdx > 0 ? devicePath[..guidIdx] : devicePath;
        foreach (var kv in friendlyNames)
        {
            if (kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return kv.Value;
            }
        }

        return string.Empty;
    }

    public bool SetWallpaper(string monitorDevicePath, string imagePath)
    {
        if (string.IsNullOrWhiteSpace(monitorDevicePath) ||
            string.IsNullOrWhiteSpace(imagePath) ||
            !File.Exists(imagePath))
        {
            return false;
        }

        ExecuteWithRetry(wp => wp.SetWallpaper(monitorDevicePath, imagePath));
        return true;
    }

    public void SetPosition(DesktopWallpaperPosition position)
    {
        ExecuteWithRetry(wp =>
        {
            var current = wp.GetPosition();
            if (current != position)
            {
                wp.SetPosition(position);
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ResetInstance();
    }
}
