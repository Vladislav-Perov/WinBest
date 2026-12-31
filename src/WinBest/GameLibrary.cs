using System.IO;
using System.Text.Json;

namespace WinBest;

public sealed record GameTitle(string Store, string Id, string Name)
{
    internal const string Steam = "Steam", Epic = "Epic Games", Gog = "GOG";
    internal bool Valid() => Name is { Length: > 0 and <= 256 } && !string.IsNullOrWhiteSpace(Name) && !Name.Any(char.IsControl)
        && Id is { Length: > 0 and <= 256 } && !string.IsNullOrWhiteSpace(Id) && !Id.Any(char.IsControl) && Store switch
        {
            Steam => uint.TryParse(Id, out uint id) && id > 0 && id.ToString() == Id,
            Gog => Id.All(char.IsAsciiDigit),
            Epic => true,
            _ => false
        };

    // Use the store's protocol only. GOG uses the same confirmed EXE launch as a manual game.
    internal string? LaunchUri(string path) => Store switch
    {
        Steam => $"steam://rungameid/{Id}",
        Epic => $"com.epicgames.launcher://apps/{Uri.EscapeDataString(path.Replace('\\', '/'))}?action=launch&silent=true",
        _ => null
    };
}

internal sealed record LibraryGame(GameTitle Title, string Folder, string[] Options, string? Suggested);
internal sealed record LibraryScan(int Libraries, int Ignored, int Missing, int Errors, LibraryGame[] Games)
{
    internal static LibraryScan Merge(params LibraryScan[] scans)
    {
        var seen = new HashSet<(string Store, string Id)>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var games = new List<LibraryGame>();
        foreach (var game in scans.SelectMany(scan => scan.Games))
        {
            if (!seen.Add((game.Title.Store, game.Title.Id))) continue;
            var options = game.Options.Where(paths.Add).ToArray();
            if (options.Length == 0) continue;
            games.Add(game with { Options = options, Suggested = options.Contains(game.Suggested) ? game.Suggested : null });
        }
        return new(scans.Sum(x => x.Libraries), scans.Sum(x => x.Ignored), scans.Sum(x => x.Missing),
            scans.Sum(x => x.Errors), games.OrderBy(g => g.Title.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }
}

internal static class GameLibrary
{
    internal static LibraryScan Scan(CancellationToken token)
    {
        LibraryScan Read(Func<LibraryScan> scan)
        {
            token.ThrowIfCancellationRequested();
            try { return scan(); }
            catch (Exception e) when (Unreadable(e)) { return new(0, 0, 0, 1, []); }
        }
        return LibraryScan.Merge(Read(() => SteamLibrary.Scan(SteamLibrary.Locate(), token)),
            Read(() => EpicLibrary.Scan(token)), Read(() => GogLibrary.Scan(token)));
    }

    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    internal static bool Unreadable(Exception e) => e is JsonException or IOException or InvalidDataException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or System.Security.SecurityException;

    internal static bool Local(string path) => Path.IsPathFullyQualified(path) && char.IsAsciiLetter(path[0]) && path[1] == ':'
        && new DriveInfo(path[..3]).DriveType is DriveType.Fixed or DriveType.Removable;


    static readonly HashSet<string> ExcludeFolders = new(CI)
    {
        "redist", "_commonredist", "directx", "engine", "tools", "support", "installer", "crashreporter",
        "easyanticheat", "battleye", "plugins", "mods", "content", "extras", "prereqs", "thirdparty"
    };
    static readonly string[] ExcludeNames =
    [
        "launcher", "launchhelper", "updater", "setup", "unins", "install", "redist", "crash", "errorreport",
        "dedicated", "server", "anticheat", "battleye", "unitycrash", "service", "helper", "diagnostic",
        "vc_redist", "dotnetfx", "dxweb", "editor", "bootstrapper", "prereq", "dowser", "steamclient",
        "galaxyclient", "galaxycommunication", "eosoverlay", "epicwebhelper"
    ];

    internal static string[] Executables(string folder, CancellationToken token)
    {
        var found = new List<string>();
        var pending = new Queue<(string Path, int Depth)>();
        pending.Enqueue((folder, 0));
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        int visited = 0;
        while (pending.TryDequeue(out var current) && ++visited <= 180)
        {
            token.ThrowIfCancellationRequested();
            foreach (var file in Directory.EnumerateFiles(current.Path, "*.exe", options))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (name.Length == 0 || !CI.Equals(Path.GetExtension(file), ".exe") ||
                    ExcludeNames.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase)) ||
                    CI.Equals(name,"steam") || CI.Equals(name,"start_protected_game")) continue;
                found.Add(file);
                if (found.Count >= 100) return found.ToArray();
            }
            if (current.Depth == 4) continue;
            foreach (var dir in Directory.EnumerateDirectories(current.Path, "*", options))
            {
                var name = Path.GetFileName(dir);
                if (ExcludeFolders.Contains(name) || name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase)) continue;
                pending.Enqueue((dir, current.Depth + 1));
                if (pending.Count >= 180) break;
            }
        }
        return found.Order(CI).ToArray();
    }


    internal static string? Suggest(string[] files, IEnumerable<string> launches)
    {
        // Unreal's top-level executable frequently hands off to a separate process.
        if (files.Length > 1 && files.Any(f => f.EndsWith("-Shipping.exe", StringComparison.OrdinalIgnoreCase))) return null;
        var candidates = launches.ToHashSet(CI);
        var direct = files.Where(candidates.Contains).ToArray();
        return direct.Length == 1 ? direct[0] : null;
    }


    internal static bool ValidChoice(LibraryGame game, string path)
    {
        if (!game.Options.Contains(path, CI) || !File.Exists(path) || !CI.Equals(Path.GetExtension(path), ".exe")) return false;
        string folder = Path.GetFullPath(game.Folder);
        string relative = Path.GetRelativePath(folder, path);
        if (Path.IsPathRooted(relative) || relative.StartsWith(@"..\", StringComparison.Ordinal)) return false;
        string check = folder;
        if (File.GetAttributes(check).HasFlag(FileAttributes.ReparsePoint)) return false;
        foreach (var part in relative.Split('\\'))
        {
            check = Path.Combine(check, part);
            if (File.GetAttributes(check).HasFlag(FileAttributes.ReparsePoint)) return false;
        }
        return true;
    }
}
