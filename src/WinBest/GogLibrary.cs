using Microsoft.Win32;
using System.IO;
using static WinBest.GameLibrary;

namespace WinBest;

internal sealed record GogInstall(string Id, string Name, string Folder, string Exe);

internal static class GogLibrary
{
    internal static LibraryScan Scan(CancellationToken token)
    {
        var reader = new StoreReader(token);
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            reader.TryRead(() =>
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var games = root.OpenSubKey(@"SOFTWARE\GOG.com\Games");
                if (games == null) return;
                reader.Sources++;
                foreach (string key in games.GetSubKeyNames())
                    reader.TryRead(() =>
                    {
                        using var game = games.OpenSubKey(key);
                        if (game == null) return;
                        string Value(string name) => game.GetValue(name)?.ToString() ?? "";
                        var id = Value("gameID");
                        if (id.Length == 0) id = key;
                        var exe = Value("exe");
                        ReadInstall(reader, new(id, Value("gameName"), Value("path"), exe.Length > 0 ? exe : Value("exeFile")));
                    });
            });
        }
        var system = Path.GetPathRoot(Environment.SystemDirectory)!;
        var galaxy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "GOG Galaxy", "Games");
        return LibraryScan.Merge(reader.Result(), ScanFolder(Path.Combine(system, "GOG Games"), token), ScanFolder(galaxy, token));
    }

    internal static void ReadInstall(StoreReader reader, GogInstall game)
    {
        if (game.Id.Length == 0 || !game.Id.All(char.IsAsciiDigit) || !Local(game.Folder))
        { reader.Ignored++; return; }
        string info = Path.Combine(game.Folder, $"goggame-{game.Id}.info");
        if (File.Exists(info)) ReadInfo(reader, info, game);
        else reader.Add(new(GameTitle.Gog, game.Id, game.Name), game.Folder, game.Exe);
    }

    // Only inspect the selected folder and its direct children for GOG metadata.
    internal static LibraryScan ScanFolder(string folder, CancellationToken token)
    {
        var reader = new StoreReader(token);
        reader.TryRead(() =>
        {
            if (!Local(folder) || !Directory.Exists(folder) || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) return;
            reader.Sources++;
            var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            foreach (var dir in Directory.EnumerateDirectories(folder, "*", options).Prepend(folder))
                reader.TryRead(() =>
                {
                    foreach (var path in Directory.EnumerateFiles(dir, "goggame-*.info", options))
                        reader.TryRead(() => ReadInfo(reader, path, null));
                });
        });
        return reader.Result();
    }

    static void ReadInfo(StoreReader reader, string file, GogInstall? fallback)
    {
        var data = StoreReader.Read(file);
        string id = data.Field("gameId"), root = data.Field("rootGameId");
        if (id.Length == 0 || !id.All(char.IsAsciiDigit) ||
            !Path.GetFileName(file).Equals($"goggame-{id}.info", StringComparison.OrdinalIgnoreCase))
        { reader.Errors++; return; }
        if (root.Length > 0 && root != id) { reader.Ignored++; return; }
        var tasks = data.Items("playTasks").Where(t => t.Flag("isPrimary") &&
            t.Field("type") is "" or "FileTask").Select(t => t.Field("path")).Where(p => p.Length != 0).ToArray();
        if (tasks.Length == 0 && fallback != null) tasks = [fallback.Exe];
        string name = data.Field("name");
        if (name.Length == 0 && fallback != null) name = fallback.Name;
        reader.Add(new(GameTitle.Gog, id, name), Path.GetDirectoryName(file)!, tasks);
    }
}
