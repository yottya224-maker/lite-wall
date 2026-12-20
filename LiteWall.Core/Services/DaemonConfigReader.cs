using System.IO;
using System.Text;
using LiteWall.Interop;
using LiteWall.Models;

namespace LiteWall.Services;

/// <summary>
/// Zero-dependency config loader for the ultra-lightweight daemon.
/// Never references System.Text.Json so System.Text.Json.dll (~1.5MB + 10 transitive modules)
/// is never loaded into the resident daemon process.
/// </summary>
public static class DaemonConfigReader
{
    public static string DaemonConfigPath => Path.Combine(ConfigService.AppDataDirectory, "daemon.tsv");

    public static void WriteSnapshot(AppConfig config)
    {
        try
        {
            Directory.CreateDirectory(ConfigService.AppDataDirectory);
            var sb = new StringBuilder(1024);
            sb.Append("v1\t").Append((int)config.Position)
              .Append('\t').Append(config.PauseOnFullscreen ? '1' : '0')
              .Append('\t').Append(config.AutoStart ? '1' : '0')
              .Append('\t').Append(config.ShareImagesAcrossMonitors ? '1' : '0')
              .Append('\n');

            foreach (var img in config.SharedImages)
            {
                if (!string.IsNullOrWhiteSpace(img))
                {
                    sb.Append("S\t").Append(img).Append('\n');
                }
            }

            foreach (var kv in config.Monitors)
            {
                var mc = kv.Value;
                sb.Append("M\t").Append(kv.Key)
                  .Append('\t').Append((int)mc.Mode)
                  .Append('\t').Append(mc.GetClampedIntervalSeconds())
                  .Append('\t').Append((int)mc.GetEffectiveOrder())
                  .Append('\t').Append(mc.StaticImagePath ?? string.Empty)
                  .Append('\n');

                foreach (var img in mc.SlideshowImages)
                {
                    if (!string.IsNullOrWhiteSpace(img))
                    {
                        sb.Append("I\t").Append(kv.Key).Append('\t').Append(img).Append('\n');
                    }
                }
            }

            var temp = $"{DaemonConfigPath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(false));
            File.Move(temp, DaemonConfigPath, overwrite: true);
        }
        catch
        {
            // Best effort snapshot
        }
    }

    public static AppConfig Load(string? jsonConfigPath = null)
    {
        var jsonPath = jsonConfigPath ?? ConfigService.DefaultConfigPath;

        // Fast path: use daemon.tsv if it exists and is at least as new as config.json
        if (jsonConfigPath == null && File.Exists(DaemonConfigPath))
        {
            try
            {
                bool isFresh = !File.Exists(jsonPath) ||
                               File.GetLastWriteTimeUtc(DaemonConfigPath) >= File.GetLastWriteTimeUtc(jsonPath);
                if (isFresh)
                {
                    return ReadSnapshot(DaemonConfigPath);
                }
            }
            catch
            {
                // Fall back to direct JSON scanner
            }
        }

        // Fallback: zero-dependency minimal JSON parser for direct config.json edits
        if (!File.Exists(jsonPath))
        {
            return new AppConfig();
        }

        try
        {
            var json = File.ReadAllText(jsonPath, Encoding.UTF8);
            var parser = new MinimalJsonParser(json);
            var config = parser.ParseAppConfig();
            if (config.ShareImagesAcrossMonitors && config.SharedImages.Count == 0)
            {
                config.MergeAllMonitorImagesIntoShared();
            }
            return config;
        }
        catch (Exception ex)
        {
            ConfigService.LogError("DaemonConfigReader.Load", ex);
            return new AppConfig();
        }
    }

    private static AppConfig ReadSnapshot(string path)
    {
        var config = new AppConfig();
        var lines = File.ReadAllLines(path, Encoding.UTF8);
        foreach (var line in lines)
        {
            if (line.Length == 0)
            {
                continue;
            }

            var parts = line.Split('\t');
            switch (parts[0])
            {
                case "v1" when parts.Length >= 5:
                    if (int.TryParse(parts[1], out int pos)) config.Position = (DesktopWallpaperPosition)pos;
                    config.PauseOnFullscreen = parts[2] == "1";
                    config.AutoStart = parts[3] == "1";
                    config.ShareImagesAcrossMonitors = parts[4] == "1";
                    break;
                case "S" when parts.Length >= 2:
                    config.SharedImages.Add(parts[1]);
                    break;
                case "M" when parts.Length >= 6:
                    var mc = config.GetOrCreateMonitor(parts[1]);
                    if (int.TryParse(parts[2], out int mode)) mc.Mode = (MonitorMode)mode;
                    if (int.TryParse(parts[3], out int interval)) mc.IntervalSeconds = interval;
                    if (int.TryParse(parts[4], out int order)) mc.SetOrder((PlaybackOrder)order);
                    mc.StaticImagePath = string.IsNullOrEmpty(parts[5]) ? null : parts[5];
                    mc.IntervalSeconds = mc.GetClampedIntervalSeconds();
                    break;
                case "I" when parts.Length >= 3:
                    config.GetOrCreateMonitor(parts[1]).SlideshowImages.Add(parts[2]);
                    break;
            }
        }

        if (config.ShareImagesAcrossMonitors && config.SharedImages.Count == 0)
        {
            config.MergeAllMonitorImagesIntoShared();
        }

        return config;
    }

    private sealed class MinimalJsonParser
    {
        private readonly string _s;
        private int _i;

        public MinimalJsonParser(string s) => _s = s;

        public AppConfig ParseAppConfig()
        {
            var cfg = new AppConfig();
            SkipWs();
            if (!TryConsume('{')) return cfg;

            while (true)
            {
                SkipWs();
                if (TryConsume('}')) break;
                var key = ReadString();
                SkipWs();
                TryConsume(':');
                SkipWs();

                if (string.Equals(key, "Position", StringComparison.OrdinalIgnoreCase))
                {
                    cfg.Position = ParsePosition();
                }
                else if (string.Equals(key, "PauseOnFullscreen", StringComparison.OrdinalIgnoreCase))
                {
                    cfg.PauseOnFullscreen = ReadBool();
                }
                else if (string.Equals(key, "AutoStart", StringComparison.OrdinalIgnoreCase))
                {
                    cfg.AutoStart = ReadBool();
                }
                else if (string.Equals(key, "ShareImagesAcrossMonitors", StringComparison.OrdinalIgnoreCase))
                {
                    cfg.ShareImagesAcrossMonitors = ReadBool();
                }
                else if (string.Equals(key, "SharedImages", StringComparison.OrdinalIgnoreCase))
                {
                    cfg.SharedImages = ReadStringArray();
                }
                else if (string.Equals(key, "Monitors", StringComparison.OrdinalIgnoreCase))
                {
                    ParseMonitors(cfg);
                }
                else
                {
                    SkipValue();
                }

                SkipWs();
                TryConsume(',');
            }

            return cfg;
        }

        private void ParseMonitors(AppConfig cfg)
        {
            if (!TryConsume('{')) { SkipValue(); return; }
            while (true)
            {
                SkipWs();
                if (TryConsume('}')) break;
                var devicePath = ReadString();
                SkipWs();
                TryConsume(':');
                SkipWs();
                var mc = ParseMonitorConfig(devicePath);
                cfg.Monitors[devicePath] = mc;
                SkipWs();
                TryConsume(',');
            }
        }

        private MonitorConfig ParseMonitorConfig(string devicePath)
        {
            var mc = new MonitorConfig { MonitorDevicePath = devicePath };
            if (!TryConsume('{')) { SkipValue(); return mc; }
            while (true)
            {
                SkipWs();
                if (TryConsume('}')) break;
                var key = ReadString();
                SkipWs();
                TryConsume(':');
                SkipWs();

                if (string.Equals(key, "Mode", StringComparison.OrdinalIgnoreCase))
                {
                    var s = ReadScalarAsString();
                    if (int.TryParse(s, out int n)) mc.Mode = (MonitorMode)n;
                    else if (Enum.TryParse<MonitorMode>(s, true, out var em)) mc.Mode = em;
                }
                else if (string.Equals(key, "StaticImagePath", StringComparison.OrdinalIgnoreCase))
                {
                    mc.StaticImagePath = Peek() == 'n' ? ReadNull() : ReadString();
                }
                else if (string.Equals(key, "SlideshowImages", StringComparison.OrdinalIgnoreCase))
                {
                    mc.SlideshowImages = ReadStringArray();
                }
                else if (string.Equals(key, "IntervalSeconds", StringComparison.OrdinalIgnoreCase))
                {
                    mc.IntervalSeconds = ReadInt(60);
                }
                else if (string.Equals(key, "Shuffle", StringComparison.OrdinalIgnoreCase))
                {
                    mc.Shuffle = ReadBool();
                }
                else if (string.Equals(key, "Order", StringComparison.OrdinalIgnoreCase))
                {
                    if (Peek() == 'n')
                    {
                        _ = ReadNull();
                        mc.Order = null;
                    }
                    else
                    {
                        var s = ReadScalarAsString();
                        if (int.TryParse(s, out int n)) mc.Order = (PlaybackOrder)n;
                        else if (Enum.TryParse<PlaybackOrder>(s, true, out var eo)) mc.Order = eo;
                    }
                }
                else
                {
                    SkipValue();
                }

                SkipWs();
                TryConsume(',');
            }

            mc.IntervalSeconds = mc.GetClampedIntervalSeconds();
            return mc;
        }

        private DesktopWallpaperPosition ParsePosition()
        {
            var s = ReadScalarAsString();
            if (int.TryParse(s, out int n)) return (DesktopWallpaperPosition)n;
            if (Enum.TryParse<DesktopWallpaperPosition>(s, true, out var e)) return e;
            return DesktopWallpaperPosition.Fill;
        }

        private List<string> ReadStringArray()
        {
            var list = new List<string>();
            if (!TryConsume('[')) { SkipValue(); return list; }
            while (true)
            {
                SkipWs();
                if (TryConsume(']')) break;
                if (Peek() == '"') list.Add(ReadString());
                else SkipValue();
                SkipWs();
                TryConsume(',');
            }
            return list;
        }

        private string ReadString()
        {
            SkipWs();
            if (!TryConsume('"')) return string.Empty;
            var sb = new StringBuilder();
            while (_i < _s.Length)
            {
                char c = _s[_i++];
                if (c == '"') break;
                if (c == '\\' && _i < _s.Length)
                {
                    char e = _s[_i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u' when _i + 4 <= _s.Length:
                            var hex = _s.Substring(_i, 4);
                            if (ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out ushort code))
                            {
                                sb.Append((char)code);
                            }
                            _i += 4;
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private string ReadScalarAsString()
        {
            SkipWs();
            if (Peek() == '"') return ReadString();
            int start = _i;
            while (_i < _s.Length && _s[_i] is not (',' or '}' or ']' or ' ' or '\t' or '\r' or '\n'))
            {
                _i++;
            }
            return _s.Substring(start, _i - start);
        }

        private bool ReadBool()
        {
            var s = ReadScalarAsString();
            return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
        }

        private int ReadInt(int fallback)
        {
            var s = ReadScalarAsString();
            return int.TryParse(s, out int v) ? v : fallback;
        }

        private string? ReadNull()
        {
            _ = ReadScalarAsString();
            return null;
        }

        private void SkipValue()
        {
            SkipWs();
            char c = Peek();
            if (c == '"') { _ = ReadString(); return; }
            if (c == '{')
            {
                _i++;
                int depth = 1;
                while (_i < _s.Length && depth > 0)
                {
                    char ch = _s[_i];
                    if (ch == '"') _ = ReadString();
                    else { if (ch == '{') depth++; else if (ch == '}') depth--; _i++; }
                }
                return;
            }
            if (c == '[')
            {
                _i++;
                int depth = 1;
                while (_i < _s.Length && depth > 0)
                {
                    char ch = _s[_i];
                    if (ch == '"') _ = ReadString();
                    else { if (ch == '[') depth++; else if (ch == ']') depth--; _i++; }
                }
                return;
            }
            _ = ReadScalarAsString();
        }

        private void SkipWs()
        {
            while (_i < _s.Length && _s[_i] is ' ' or '\t' or '\r' or '\n') _i++;
        }

        private char Peek() => _i < _s.Length ? _s[_i] : '\0';

        private bool TryConsume(char expected)
        {
            if (_i < _s.Length && _s[_i] == expected)
            {
                _i++;
                return true;
            }
            return false;
        }
    }
}
