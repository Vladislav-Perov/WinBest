using System.IO;
using System.Text.Json;
using static WinBest.GameLibrary;

namespace WinBest;

// Read only the fields needed for local discovery. No launch arguments, URLs or scripts.
internal sealed class StoreReader(CancellationToken token)
{
    internal int Ignored, Missing, Errors, Sources;
    readonly List<LibraryGame> games = [];
    readonly HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
    internal LibraryScan Result() => new(Sources, Ignored, Missing, Errors, [.. games]);

    internal void TryRead(Action read)
    {
        token.ThrowIfCancellationRequested();
        try { read(); }
        catch (Exception e) when (Unreadable(e) || e is InvalidOperationException) { Errors++; }
    }

    internal static JsonElement Read(string file)
    {
        using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length is 0 or > 4_000_000) throw new InvalidDataException();
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        ReadOnlySpan<byte> json = bytes;
        if (json.StartsWith(System.Text.Encoding.UTF8.Preamble)) json = json[3..];
        var root = JsonSerializer.Deserialize<JsonElement>(json, new JsonSerializerOptions { MaxDepth = 32 });
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        return root;
    }

    internal void Add(GameTitle title, string location, params string[] launches)
    {
        token.ThrowIfCancellationRequested();
        if (!title.Valid() || !Local(location)) { Errors++; return; }
        if (ids.Contains(title.Id)) return;
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location));
        if (Path.GetPathRoot(folder) == folder || location.Replace('/', '\\').Split('\\').Contains(".."))
        { Errors++; return; }
        if (!Directory.Exists(folder) || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
        { Missing++; return; }
        var files = Executables(folder, token);
        if (files.Length == 0) { Missing++; return; }
        var paths = new List<string>();
        foreach (var launch in launches.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            string target = Path.GetFullPath(launch.Replace('/', '\\'), folder);
            if (!target.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)
                || launch.Replace('/', '\\').Split('\\').Contains(".."))
            { Errors++; return; }
            paths.Add(target);
        }
        games.Add(new(title, folder, files, Suggest(files, paths)));
        ids.Add(title.Id);
    }
}

internal static class StoreFields
{
    internal static string Field(this JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) &&
        value.ValueKind is JsonValueKind.String or JsonValueKind.Number ? value.ToString() : "";

    internal static bool Flag(this JsonElement item, string key, bool fallback = false)
    {
        if (!item.TryGetProperty(key, out var value)) return fallback;
        return bool.TryParse(value.ToString(), out bool flag) ? flag : throw new InvalidDataException();
    }

    internal static IEnumerable<JsonElement> Items(this JsonElement item, string key)
    {
        if (!item.TryGetProperty(key, out var value)) yield break;
        if (value.ValueKind != JsonValueKind.Array) throw new InvalidDataException();
        foreach (var child in value.EnumerateArray())
            if (child.ValueKind == JsonValueKind.Object) yield return child;
    }
}
