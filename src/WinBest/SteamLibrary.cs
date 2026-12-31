using Microsoft.Win32;
using System.IO;
using static WinBest.GameLibrary;

namespace WinBest;

public sealed record SteamTitle(uint AppId, string Name);

internal static class SteamLibrary
{
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    static readonly HashSet<uint> NonGames = [228980, 431960, 629520, 1905180];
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

    internal static LibraryScan Scan(string? root, CancellationToken token = default)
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
        var games = new List<LibraryGame>();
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
                var game = new GameTitle(GameTitle.Steam, title.AppId.ToString(), title.Name);
                string? suggested = title.AppId == 1091500
                    ? files.FirstOrDefault(f => CI.Equals(Path.GetRelativePath(folder, f), @"bin\x64\Cyberpunk2077.exe"))
                    : Suggest(files, files.Where(f => meta?.Executables.Contains(Path.GetRelativePath(folder, f), CI) == true));
                games.Add(new(game, folder, files, suggested));
            }
            catch (Exception e) when (Unreadable(e)) { errors++; }
        }
        return new(libraries, ignored, missing, errors, games.DistinctBy(g => g.Title.Id)
            .OrderBy(g => g.Title.Name, CI).ToArray());
    }

}
