using Microsoft.Win32;
using System.IO;

namespace WinBest;

public sealed record SteamTitle(uint AppId, string Name);
internal sealed record SteamGame(SteamTitle Title, string Folder, string[] Options, string? Suggested);
internal sealed record SteamScan(int Libraries, int Ignored, int Missing, int Errors, SteamGame[] Games);

internal static class SteamLibrary
{
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    static readonly HashSet<uint> NonGames = [228980, 431960, 629520, 1905180];
    internal static bool Unreadable(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or System.Security.SecurityException;

    internal static string? Locate()
    {
        foreach (var (key, name) in new[]
        {
            (@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
            (@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            (@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath")
        })
        {
            try
            {
                if (Registry.GetValue(key, name, null) is string root && Local(root) && Directory.Exists(root))
                    return Path.GetFullPath(root);
            }
            catch (Exception e) when (Unreadable(e)) { }
        }
        var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        return Directory.Exists(standard) ? standard : null;
    }

    static bool Local(string path) => Path.IsPathFullyQualified(path) && char.IsAsciiLetter(path[0]) && path[1] == ':'
        && new DriveInfo(path[..3]).DriveType is DriveType.Fixed or DriveType.Removable;

    internal static SteamScan Scan(string? root, CancellationToken token = default)
    {
        if (root == null || !Local(root)) return new(0, 0, 0, 0, []);
        int errors = 0, missing = 0, ignored = 0, libraries = 0;
        var roots = new HashSet<string>(CI) { Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) };
        var installed = new List<(SteamTitle Title, string Folder)>();
        string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) vdf = Path.Combine(root, "config", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            try
            {
                foreach (var (parent, key, value) in SteamText.Entries(vdf))
                {
                    bool entry = uint.TryParse(parent, out _) && CI.Equals(key, "path") ||
                        CI.Equals(parent, "libraryfolders") && uint.TryParse(key, out _);
                    if (entry && Local(value)) roots.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)));
                }
            }
            catch (Exception e) when (Unreadable(e)) { errors++; }
        }

        foreach (var library in roots)
        {
            token.ThrowIfCancellationRequested();
            string apps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(apps)) { errors++; continue; }
            libraries++;
            try
            {
                foreach (var manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var fields = new Dictionary<string, string>(CI);
                        foreach (var (parent, key, value) in SteamText.Entries(manifest))
                            if (CI.Equals(parent, "AppState")) fields[key] = value;
                        if (!uint.TryParse(fields.GetValueOrDefault("appid"), out uint id) || id == 0 ||
                            !CI.Equals(Path.GetFileName(manifest), $"appmanifest_{id}.acf") ||
                            fields.GetValueOrDefault("installdir") is not { Length: > 0 } dir ||
                            dir is "." or ".." || dir.TrimEnd(' ', '.') != dir || dir.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                            fields.GetValueOrDefault("name") is not { Length: > 0 and <= 256 } name || name.Any(char.IsControl))
                        { errors++; continue; }
                        if (NonGames.Contains(id)) { ignored++; continue; }
                        var folder = Path.Combine(apps, "common", dir);
                        if (!Directory.Exists(folder) || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint) ||
                            fields.TryGetValue("StateFlags", out string? state) && (!uint.TryParse(state, out var bits) || (bits & 4) == 0))
                        { missing++; continue; }
                        installed.Add((new(id, name), folder));
                    }
                    catch (Exception e) when (Unreadable(e)) { errors++; }
                }
            }
            catch (Exception e) when (Unreadable(e)) { errors++; }
        }

        var metadata = SteamMetadata.Read(root, installed.Select(x => x.Title.AppId).ToHashSet(), token);
        var games = new List<SteamGame>();
        foreach (var (title, folder) in installed)
        {
            token.ThrowIfCancellationRequested();
            var meta = metadata.GetValueOrDefault(title.AppId);
            if (meta != null && meta.Type.ToLowerInvariant() is not ("game" or "demo" or "mod"))
            { ignored++; continue; }
            try
            {
                var files = Executables(folder, token);
                if (files.Length == 0) { missing++; continue; }
                games.Add(new(title, folder, files, Suggest(title, folder, files, meta)));
            }
            catch (Exception e) when (Unreadable(e)) { errors++; }
        }
        return new(libraries, ignored, missing, errors, games.DistinctBy(g => g.Title.AppId)
            .OrderBy(g => g.Title.Name, CI).ToArray());
    }

    static readonly HashSet<string> ExcludeFolders = new(CI)
    {
        "redist", "_commonredist", "directx", "engine", "tools", "support", "installer", "crashreporter",
        "easyanticheat", "battleye", "plugins", "mods", "content", "extras", "prereqs", "thirdparty"
    };
    static readonly string[] ExcludeNames =
    [
        "launcher", "launchhelper", "updater", "setup", "unins", "install", "redist", "crash", "errorreport",
        "dedicated", "server", "anticheat", "battleye", "unitycrash", "service", "helper", "diagnostic",
        "vc_redist", "dotnetfx", "dxweb", "editor", "bootstrapper", "prereq", "dowser", "steamclient"
    ];

    static string[] Executables(string folder, CancellationToken token)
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

    internal static string? Suggest(SteamTitle title, string folder, string[] files, SteamMetadata? info)
    {
        if (title.AppId == 1091500)
            return files.FirstOrDefault(f => CI.Equals(Path.GetRelativePath(folder, f), @"bin\x64\Cyberpunk2077.exe"));
        if (info == null) return null;
        // Unreal's top-level executable frequently hands off to a separate process.
        if (files.Length > 1 && files.Any(f => f.EndsWith("-Shipping.exe", StringComparison.OrdinalIgnoreCase))) return null;
        var direct = files.Where(f => info.Executables.Contains(Path.GetRelativePath(folder, f), CI)).ToArray();
        return direct.Length == 1 ? direct[0] : null;
    }

    internal static bool ValidChoice(SteamGame game, string path)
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
