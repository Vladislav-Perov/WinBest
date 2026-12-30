using System.IO;
using System.Text;
using WinBest;

internal static class SteamChecks
{
    internal static void Run(string temp, Action<bool, string> check)
    {
        string steam = Path.Combine(temp, "Steam"), extra = Path.Combine(temp, "Games on A");
        string apps = Directory.CreateDirectory(Path.Combine(steam, "steamapps")).FullName;
        string library = Directory.CreateDirectory(Path.Combine(extra, "steamapps")).FullName;
        string vdf = Path.Combine(apps, "libraryfolders.vdf");
        string escaped = extra.Replace(@"\", @"\\");
        File.WriteAllText(vdf, $$"""
            "libraryfolders" {
                "1" { "path" "{{escaped}}" "apps" { "123" "33" } }
                "2" { "path" "{{escaped}}" }
            }
            """);
        void Manifest(string source, uint id, string name, string folder, int flags = 4) =>
            File.WriteAllText(Path.Combine(source, $"appmanifest_{id}.acf"), $$"""
                "AppState"
                {
                  "appid" "{{id}}" "name" "{{name}}" "installdir" "{{folder}}"
                  "StateFlags" "{{flags}}" // Ignore nested values
                  "UserConfig" { "name" "Unrelated" }
                }
                """);
        string Exe(string source, string folder, string relative)
        {
            string path = Path.Combine(source, "common", folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
            return path;
        }

        Manifest(apps, 101, "Гонки", "Race");
        string racer = Exe(apps, "Race", "Race.exe");
        Exe(apps, "Race", "RaceServer.exe");
        Exe(apps, "Race", "UnityCrashHandler64.exe");
        Exe(apps, "Race", @"tools\Special.exe");
        Manifest(library, 1091500, "Cyberpunk 2077", "Cyberpunk 2077", 6);
        string cyber = Exe(library, "Cyberpunk 2077", @"bin\x64\Cyberpunk2077.exe");
        Exe(library, "Cyberpunk 2077", "REDprelauncher.exe");
        Manifest(library, 200, "Two options", "Double");
        Exe(library, "Double", "Double.exe");
        Exe(library, "Double", @"Binaries\Win64\Double-Win64-Shipping.exe");
        Manifest(library, 228980, "Shared", "Shared");
        Manifest(library, 210, "Stale", "Missing");
        Manifest(library, 220, "Invalid", "..");
        Manifest(library, 225, "Invalid", @"..\Elsewhere");
        Manifest(library, 230, "Partial", "Partial", 2);
        File.WriteAllText(Path.Combine(library, "appmanifest_235.acf"), "\"AppState\" {\"broken");
        File.WriteAllText(Path.Combine(library, "appmanifest_236.acf.tmp"), "ignore");
        var scan = SteamLibrary.Scan(steam);
        check(scan.Libraries == 2 && scan.Games.Length == 3 && scan.Errors == 3 && scan.Missing == 2 && scan.Ignored == 1,
            "Steam finds multiple roots, skips incomplete, malformed and unsafe entries");
        var cp = scan.Games.Single(s => s.Title.AppId == 1091500);
        var game = scan.Games.Single(s => s.Title.AppId == 101);
        var ambiguous = scan.Games.Single(s => s.Title.AppId == 200);
        check(cp.Options.Single() == cyber && cp.Suggested == cyber && game.Options.Single() == racer &&
            game.Suggested == null && game.Title.Name == "Гонки", "Only actual game paths and no guessing without cache");
        check(ambiguous.Suggested == null && SteamLibrary.Suggest(ambiguous.Title, ambiguous.Folder, ambiguous.Options,
            new("Game", ["Double.exe"])) == null, "Ask before choosing a shipping binary or wrapper");
        File.WriteAllText(vdf, "\"libraryfolders\" { \"1\" \"" + escaped + "\" }");
        check(SteamLibrary.Scan(steam).Libraries == 2, "Legacy Steam folders");
        var cache = Directory.CreateDirectory(Path.Combine(steam, "appcache", "appinfo"));
        WriteCache(Path.Combine(cache.FullName, "appinfo_01.vdf"), 101, "Game", "Race.exe");
        File.WriteAllBytes(Path.Combine(cache.FullName, "appinfo_ff.vdf"), new byte[44]);
        check(SteamLibrary.Scan(steam).Games.Single(g => g.Title.AppId == 101).Suggested == racer,
            "Steam metadata chooses a local launch EXE");
        string shard = Path.Combine(cache.FullName, "appinfo_01.vdf");
        var bytes = File.ReadAllBytes(shard);
        bytes[^2] = 0xff;
        File.WriteAllBytes(shard, bytes);
        check(SteamLibrary.Scan(steam).Games.Single(g => g.Title.AppId == 101).Suggested == null,
            "Incomplete Steam metadata does not preselect a game");
        WriteCache(Path.Combine(cache.FullName, "appinfo_01.vdf"), 101, "Application", "Race.exe");
        check(SteamLibrary.Scan(steam).Ignored == 2, "Skip non-game applications identified by Steam");

        var prefs = new Preferences { Common = new() { Effects = ["window"], BackgroundApps = [racer] } };
        var staged = prefs.WithSteamGames([(cp,cyber), (game,racer), (cp,cyber)]);
        check(staged.Games.Count == 2 && staged.Steam.Count == 2 && staged.Watched().Contains(cyber) &&
            staged.Common.BackgroundApps.Count == 0 && prefs.Games.Count == 0 && prefs.Common.BackgroundApps.Count == 1,
            "Steam import stages changes, de-duplicates and protects games from background rules");
        string file = Path.Combine(temp, "steam-test.json");
        Storage.Save(file, staged);
        var saved = Preferences.Load(file);
        check(saved.Steam[racer.ToUpperInvariant()].Name == "Гонки" && saved.AlreadyAdded(cp) &&
            saved.For(cyber).Effects.SequenceEqual(["window"]), "Steam metadata and inherited profile survive restart");
        File.Delete(file);
        File.Delete(racer);
        check(!SteamLibrary.ValidChoice(game, racer) && !SteamLibrary.ValidChoice(cp, ambiguous.Options.First()),
            "Reject missing or unrelated EXEs at import");
        bool rejected = false;
        try { prefs.WithSteamGames([(cp,cyber), (game,racer)]); }
        catch (InvalidOperationException) { rejected = true; }
        check(rejected && prefs.Games.Count == 0 && prefs.Steam.Count == 0 && prefs.Common.BackgroundApps.Count == 1,
            "A missing EXE rejects the entire Steam batch");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        bool cancelled = false;
        try { SteamLibrary.Scan(steam, cts.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        check(cancelled, "Cancel local Steam scan");
        Directory.Delete(steam, true);
        Directory.Delete(extra, true);
    }

    static void WriteCache(string path, uint id, string kind, string exe)
    {
        string[] names = ["appinfo", "common", "type", "config", "launch", "0", "executable"];
        byte[] table = Encoding.UTF8.GetBytes(string.Join('\0', names) + '\0');
        using var record = new MemoryStream();
        using var writer = new BinaryWriter(record);
        writer.Write(new byte[20]);
        void Key(byte type, int name) { writer.Write(type); writer.Write(name); }
        void Text(string s) => writer.Write(Encoding.UTF8.GetBytes(s + '\0'));
        Key(0,0); Key(0,1); Key(1,2); Text(kind); writer.Write((byte)8);
        Key(0,3); Key(0,4); Key(0,5); Key(1,6); Text(exe);
        writer.Write(new byte[] { 8,8,8,8,8 });
        using var output = new BinaryWriter(File.Create(path));
        output.Write(0x0756442a);
        output.Write(new byte[12]);
        output.Write(1); output.Write(80); output.Write(names.Length); output.Write(table.Length);
        output.Write((int)record.Length); output.Write(new byte[8]);
        output.Write(id); output.Write(0); output.Write((int)record.Length); output.Write(new byte[68]);
        output.Write(table); output.Write(record.ToArray());
    }
}
