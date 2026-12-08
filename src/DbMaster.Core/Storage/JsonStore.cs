using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbMaster.Core.Storage;

public static class JsonStore
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static T Load<T>(string path, Func<T> fallback)
    {
        try
        {
            if (!File.Exists(path)) return fallback();
            using var fs = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(fs, Options) ?? fallback();
        }
        catch
        {
            // A corrupt file must never stop the app from starting; keep a copy for diagnosis.
            try { File.Copy(path, path + ".corrupt", true); } catch { /* ignore */ }
            return fallback();
        }
    }

    /// <summary>Atomic save: write to a temp file then replace, so a crash never leaves a half-written file.</summary>
    public static void Save<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
            JsonSerializer.Serialize(fs, value, Options);
        File.Move(tmp, path, true);
    }

    /// <summary>Atomic save of JSON that was already serialized (see <see cref="Serialize{T}"/>).</summary>
    public static void SaveText(string path, string json)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, true);
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
}
