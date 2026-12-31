using Microsoft.Win32;
using System.IO;
using static WinBest.GameLibrary;

namespace WinBest;

internal static class EpicLibrary
{
    internal static LibraryScan Scan(CancellationToken token)
    {
        string epic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic");
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { Path.Combine(epic, "EpicGamesLauncher", "Data", "Manifests") };
        foreach (var key in new[] { @"HKEY_LOCAL_MACHINE\SOFTWARE\Epic Games\EpicGamesLauncher",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Epic Games\EpicGamesLauncher" })
        {
            try
            {
                if (Registry.GetValue(key, "AppDataPath", null) is string root && Local(root))
                    folders.Add(Path.GetFullPath(Path.Combine(root, "Manifests")));
            }
            catch (Exception e) when (Unreadable(e)) { }
        }
        return Scan(folders, Path.Combine(epic, "UnrealEngineLauncher", "LauncherInstalled.dat"), token);
    }

    internal static LibraryScan Scan(IEnumerable<string> folders, string installed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var reader = new StoreReader(token);
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static bool Tool(string id) => id.StartsWith("UE_", StringComparison.OrdinalIgnoreCase)
            || id.Equals("EpicGamesLauncher", StringComparison.OrdinalIgnoreCase);
        foreach (var folder in folders)
        {
            reader.TryRead(() =>
            {
                if (!Directory.Exists(folder)) return;
                reader.Sources++;
                foreach (var file in Directory.EnumerateFiles(folder, "*.item"))
                    reader.TryRead(() =>
                    {
                        var item = StoreReader.Read(file);
                        string id = item.Field("AppName"), main = item.Field("MainGameAppName");
                        if (id.Length == 0) { reader.Errors++; return; }
                        known.Add(id);
                        if (Tool(id) || main.Length > 0 && !main.Equals(id, StringComparison.OrdinalIgnoreCase)
                            || !item.Flag("bIsExecutable", true) || item.Field("CatalogNamespace") == "ue"
                            || item.Field("TechnicalType").ToLowerInvariant() is "dlc" or "addon" or "engine" or "software")
                        { reader.Ignored++; return; }
                        if (item.Flag("bIsIncompleteInstall") || item.Flag("bNeedsValidation"))
                        { reader.Missing++; return; }
                        reader.Add(new(GameTitle.Epic, id, item.Field("DisplayName")), item.Field("InstallLocation"),
                            item.Field("LaunchExecutable"));
                    });
            });
        }
        // Older installations can have a location but no launch metadata. Require a manual choice.
        if (File.Exists(installed)) reader.TryRead(() =>
        {
            reader.Sources++;
            foreach (var entry in StoreReader.Read(installed).Items("InstallationList"))
                reader.TryRead(() =>
                {
                    string id = entry.Field("AppName");
                    if (known.Contains(id)) return;
                    if (Tool(id) || entry.Field("NamespaceId") == "ue") { reader.Ignored++; return; }
                    string location = entry.Field("InstallLocation");
                    reader.Add(new(GameTitle.Epic, id, Path.GetFileName(Path.TrimEndingDirectorySeparator(location))), location);
                });
        });
        return reader.Result();
    }
}
