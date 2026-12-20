using System.Text.Json.Serialization;
using LiteWall.Interop;

namespace LiteWall.Models;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(MonitorConfig))]
[JsonSerializable(typeof(DesktopWallpaperPosition))]
[JsonSerializable(typeof(MonitorMode))]
[JsonSerializable(typeof(PlaybackOrder))]
[JsonSerializable(typeof(Dictionary<string, string>))]
public sealed partial class AppConfigJsonContext : JsonSerializerContext
{
    public static AppConfigJsonContext Compact { get; } = new(new System.Text.Json.JsonSerializerOptions
    {
        WriteIndented = false
    });
}
