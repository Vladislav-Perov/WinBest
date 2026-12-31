using System.IO;
using System.Text;
using System.Text.Json;
using WinBest;

internal static class StoreChecks
{
    internal static void Run(string temp, Action<bool, string> check)
    {
        string root = Directory.CreateDirectory(Path.Combine(temp, "Stores")).FullName;
        try
        {
            string Folder(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            static string Exe(string folder, string name)
            {
                string path = Path.Combine(folder, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, []);
                return path;
            }
            static void Metadata(string file, object data) =>
                File.WriteAllText(file, JsonSerializer.Serialize(data), new UTF8Encoding(true));

            string manifests = Folder("Manifests"), epic = Folder("Epic & Ё"), legacy = Folder("Legacy");
            string game = Exe(epic, @"Bin\Run.exe");
            Exe(epic, "Launcher.exe");
            Exe(epic, "EpicWebHelper.exe");
            Exe(legacy, "Player.exe");
            void Item(string id, string launch, string? main = null, bool incomplete = false) =>
                Metadata(Path.Combine(manifests, id + ".item"), new
                {
                    AppName = id, MainGameAppName = main ?? id, InstallLocation = epic, DisplayName = "Гонки",
                    LaunchExecutable = launch, LaunchCommand = "--never-use", bIsIncompleteInstall = incomplete
                });
            Item("42", "Bin/Run.exe");
            Item("dlc", "Bin/Run.exe", "42");
            Item("partial", "Bin/Run.exe", incomplete: true);
            Item("UE_5", "Bin/Run.exe");
            Item("outside", @"..\Elsewhere.exe");
            File.WriteAllText(Path.Combine(manifests, "broken.item"), "{");
            string dat = Path.Combine(root, "LauncherInstalled.dat");
            Metadata(dat, new { InstallationList = new[] {
                new { AppName = "42", InstallLocation = epic },
                new { AppName = "partial", InstallLocation = epic },
                new { AppName = "old", InstallLocation = legacy }
            } });
            var es = EpicLibrary.Scan([manifests], dat, default);
            check(es is { Ignored: 2, Errors: 2, Missing: 1, Games.Length: 2 },
                "Epic skips DLC, Unreal Engine, incomplete and malformed records, including fallback duplicates");
            var eg = es.Games.Single(g => g.Title.Id == "42");
            check(eg.Suggested == game && eg.Options.Single() == game && eg.Title.Name == "Гонки" &&
                es.Games.Single(g => g.Title.Id == "old").Suggested == null, "Epic detects nested EXE, manual choice for location-only entry");
            check(eg.Title.LaunchUri(game) == "com.epicgames.launcher://apps/" + Uri.EscapeDataString(game.Replace('\\', '/')) + "?action=launch&silent=true",
                "Epic launch encodes local path without manifest commands");

            string collection = Folder("GOG"), gog = Folder(@"GOG\Game");
            string exe = Exe(gog, @"bin\x64\Game.exe");
            Exe(gog, "Options.exe");
            Exe(gog, "GalaxyClient.exe");
            Metadata(Path.Combine(gog, "goggame-42.info"), new
            {
                gameId = "42", rootGameId = 42, name = "Гонки",
                playTasks = new object[] {
                    new { type = "FileTask", isPrimary = true, path = "bin//x64//Game.exe", arguments = "--skip" },
                    new { type = "FileTask", isPrimary = false, path = "Options.exe" },
                    new { type = "URLTask", isPrimary = true, path = "https://example.org" }
                }
            });
            Metadata(Path.Combine(gog, "goggame-43.info"), new { gameId = 43, rootGameId = 42, name = "DLC" });
            File.WriteAllText(Path.Combine(gog, "goggame-1.info"), "invalid");
            var gs = GogLibrary.ScanFolder(collection, default);
            var gg = gs.Games.Single();
            check(gs is { Errors: 1, Ignored: 1 } && gg.Suggested == exe && gg.Options.Length == 2 &&
                gg.Title.LaunchUri(exe) == null, "GOG offline metadata uses primary file task and skips DLC, URL tasks and Galaxy");
            var registry = new StoreReader(default);
            GogLibrary.ReadInstall(registry, new("42", "Old Name", gog, "Options.exe"));
            string older = Folder("Standalone");
            string other = Exe(older, "Other.exe");
            GogLibrary.ReadInstall(registry, new("44", "Standalone", older, other));
            GogLibrary.ReadInstall(registry, new("45", "Missing", Path.Combine(root, "Missing"), ""));
            check(registry.Result().Games.Select(x => x.Suggested).SequenceEqual([exe, other]) && registry.Missing == 1,
                "GOG registry records support info metadata, absolute EXE and stale installs");
            var combined = LibraryScan.Merge(es, gs, registry.Result(), GogLibrary.ScanFolder(gog, default));
            check(combined.Games.Length == 4 && combined.Games.Count(g => g.Title.Id == "42") == 2,
                "Same game ID across stores is distinct and duplicate sources are merged");
            string file = Path.Combine(root, "preferences.json");
            var oldPath = Exe(root, "SteamGame.exe");
            Metadata(file, new { Games = new[] { oldPath }, SelectedGame = oldPath,
                Steam = new Dictionary<string, SteamTitle> { [oldPath] = new(42, "Old") } });
            var previous = Preferences.Load(file);
            var next = previous.WithLibraryGames([(gg, exe), (eg, game), (gg, exe)]);
            Storage.Save(file, next);
            var saved = Preferences.Load(file);
            check(saved.SelectedGame == oldPath, "Import preserves the existing home shortcut");
            check(saved.Library.Count == 3 && saved.Library[oldPath].LaunchUri(oldPath) == "steam://rungameid/42" &&
                saved.Library[game].Store == GameTitle.Epic && saved.Library[exe].Store == GameTitle.Gog &&
                saved.AlreadyAdded(eg) && previous.Library.Count == 1 && saved.Watched().Length == 3,
                "0.6 Steam settings migrate without losing games when Epic and GOG are added");
            var manual = new Preferences { Games = [exe] };
            check(manual.WithLibraryGames([(gg, exe)]).Library.Count == 0, "Manual game retains its launch mode");
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            int cancelled = 0;
            try { EpicLibrary.Scan([manifests], dat, cancel.Token); } catch (OperationCanceledException) { cancelled++; }
            try { GogLibrary.ScanFolder(collection, cancel.Token); } catch (OperationCanceledException) { cancelled++; }
            check(cancelled == 2, "Interrupted store discovery leaves no partial selection");
        }
        finally
        {
            if (Directory.GetParent(root)?.FullName != Path.GetFullPath(temp).TrimEnd('\\')) throw new InvalidOperationException();
            Directory.Delete(root, true);
        }
    }
}
