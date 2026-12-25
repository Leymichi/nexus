using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Nexus.Core;

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(BrowserSettings))]
[JsonSerializable(typeof(SessionState))]
[JsonSerializable(typeof(List<Bookmark>))]
[JsonSerializable(typeof(List<DownloadRecord>))]
public partial class NexusJson : JsonSerializerContext;

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(HistoryEntry))]
public partial class NexusJsonLines : JsonSerializerContext;

/// <summary>
/// Reads and writes one JSON file. A write goes to a temporary file first and the previous
/// version is kept as .bak, so a crash or power loss cannot lose the user's data.
/// </summary>
public static class JsonStore
{
    public static T Load<T>(string path, JsonTypeInfo<T> type) where T : new()
    {
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                using var stream = File.OpenRead(candidate);
                if (JsonSerializer.Deserialize(stream, type) is { } value) return value;
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                // Damaged or locked: fall through to the backup, then to defaults.
            }
        }
        return new T();
    }

    public static void Save<T>(string path, T value, JsonTypeInfo<T> type)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, value, type);
            stream.Flush(flushToDisk: true);
        }
        if (File.Exists(path)) File.Replace(temp, path, path + ".bak", ignoreMetadataErrors: true);
        else File.Move(temp, path);
    }
}
