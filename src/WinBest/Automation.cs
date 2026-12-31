using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;

namespace WinBest;

public sealed class GameProfile
{
    public List<string> Effects { get; set; } = [];
    public bool BoostAC { get; set; }
    public bool Smooth { get; set; }
    public List<string> BackgroundApps { get; set; } = [];
    public bool Diagnose { get; set; }
    // Missing in 0.4 files: a saved profile then represented a complete, explicitly chosen set.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Overrides { get; set; }
    internal GameProfile Copy()
    {
        var copy = (GameProfile)MemberwiseClone();
        copy.Effects = [.. Effects];
        copy.BackgroundApps = [.. BackgroundApps];
        copy.Overrides = Overrides == null ? null : [.. Overrides];
        return copy;
    }
    [JsonIgnore] public bool Enabled => BoostAC || Effects.Count != 0 || BackgroundApps.Count > 0 || Diagnose;
    [JsonIgnore] public string Goal => Smooth ? "Ровное время кадра" : "Максимум FPS";
}

public sealed class Preferences
{
    public Dictionary<string, GameProfile> Profiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public GameProfile Common { get; set; } = new() { Effects = Effect.All.Select(e => e.Id).ToList() };
    // Read the original root-level list when loading versions up to 0.4.
    [JsonPropertyName("Effects"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? LegacyEffects { get => null; set
        {
            if (Common == null || value == null) throw new InvalidDataException("Нет списка эффектов.");
            Common.Effects = value;
        } }
    bool EnabledFor(string game) => Profiles.ContainsKey(game) ? For(game).Enabled : Common.Enabled;
    public string[] Watched() => Games.Where(EnabledFor).ToArray();
    public bool CanWatch() => Games.Any(EnabledFor);
    public List<string> Games { get; set; } = [];
    public Dictionary<string, GameTitle> Library { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    // Migrate 0.6 on load without rewriting settings until the user next saves.
    [JsonPropertyName("Steam"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, SteamTitle>? LegacySteam { get; set; }

    internal bool AlreadyAdded(LibraryGame game) => Library.Values.Any(s => s.Store == game.Title.Store && s.Id.Equals(game.Title.Id, StringComparison.OrdinalIgnoreCase)) ||
        game.Options.Intersect(Games, StringComparer.OrdinalIgnoreCase).Any();

    internal Preferences WithLibraryGames(IEnumerable<(LibraryGame Game, string Path)> selection)
    {
        if (Auto) throw new InvalidOperationException("Сначала отключите автоматику.");
        // Stage a batch separately. Cancelling approval or a failed save must not alter existing rules.
        var next = (Preferences)MemberwiseClone();
        next.Games = [.. Games];
        next.Library = new(Library, StringComparer.OrdinalIgnoreCase);
        next.Common = Common.Copy();
        next.Profiles = Profiles.ToDictionary(x => x.Key, x => x.Value.Copy(), StringComparer.OrdinalIgnoreCase);
        foreach (var (game, path) in selection)
        {
            if (next.AlreadyAdded(game)) continue;
            if (!game.Title.Valid() || !GameLibrary.ValidChoice(game, path) || string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Путь к игре изменился. Обновите список игр.\n" + path);
            next.Games.Add(path);
            next.Library.Add(path, game.Title);
        }
        next.FilterBackgroundApps();
        return next;
    }

    static readonly string[] Fields = [nameof(GameProfile.BoostAC), nameof(GameProfile.Smooth),
        nameof(GameProfile.Diagnose), nameof(GameProfile.BackgroundApps), .. Effect.All.Select(e => e.Id)];

    // Resolve each switch at use time. Never leak mutable lists from the saved preferences to the editor.
    public GameProfile For(string? game)
    {
        GameProfile? custom = null;
        if (game != null) Profiles.TryGetValue(game, out custom);
        bool Own(string field) => custom != null && (custom.Overrides == null || custom.Overrides.Contains(field));
        GameProfile Source(string field) => Own(field) ? custom! : Common;
        return new()
        {
            BoostAC = Source(nameof(GameProfile.BoostAC)).BoostAC,
            Smooth = Source(nameof(GameProfile.Smooth)).Smooth,
            Diagnose = Source(nameof(GameProfile.Diagnose)).Diagnose,
            Effects = Effect.All.Where(e => Source(e.Id).Effects.Contains(e.Id)).Select(e => e.Id).ToList(),
            BackgroundApps = [.. Source(nameof(GameProfile.BackgroundApps)).BackgroundApps],
            Overrides = custom == null ? [] : custom.Overrides == null ? [.. Fields] : [.. custom.Overrides]
        };
    }

    public void SetException(string game, GameProfile edited, string field)
    {
        if (!Games.Contains(game, StringComparer.OrdinalIgnoreCase) || !Fields.Contains(field) || edited.Overrides == null)
            throw new InvalidOperationException("Сначала выберите игру и параметр.");
        bool same = field switch
        {
            nameof(GameProfile.BoostAC) => edited.BoostAC == Common.BoostAC,
            nameof(GameProfile.Smooth) => edited.Smooth == Common.Smooth,
            nameof(GameProfile.Diagnose) => edited.Diagnose == Common.Diagnose,
            nameof(GameProfile.BackgroundApps) => new HashSet<string>(edited.BackgroundApps, StringComparer.OrdinalIgnoreCase).SetEquals(Common.BackgroundApps),
            _ => edited.Effects.Contains(field) == Common.Effects.Contains(field)
        };
        edited.Overrides.RemoveAll(id => id == field);
        if (!same) edited.Overrides.Add(field);
        if (edited.Overrides.Count == 0) Profiles.Remove(game);
        else Profiles[game] = edited;
    }

    public void FilterBackgroundApps()
    {
        foreach (var item in Profiles.Values.Append(Common))
            item.BackgroundApps.RemoveAll(path => !BackgroundPolicy.Allowed(path, Games));
    }

    public string? SelectedGame { get; set; }
    public bool Auto { get; set; }
    public static string FilePath => Path.Combine(Storage.Folder, "preferences.json");
    public static Preferences Load(string? file = null)
    {
        file ??= FilePath;
        if (!File.Exists(file)) return new();
        var p = System.Text.Json.JsonSerializer.Deserialize<Preferences>(File.ReadAllText(file));
        if (p?.Common?.Effects == null || p.Common.BackgroundApps == null || p.Games == null || p.Common.Effects.Any(id => !Effect.All.Any(e => e.Id == id))
            || p.Profiles == null || p.Profiles.Any(pair => !p.Games.Contains(pair.Key, StringComparer.OrdinalIgnoreCase)
                || pair.Value?.Effects == null || pair.Value.BackgroundApps == null || pair.Value.Overrides?.Any(id => !Fields.Contains(id)) == true
                || pair.Value.Effects.Any(id => !Effect.All.Any(e => e.Id == id)))
            || p.Games.Any(g => !Path.IsPathFullyQualified(g) || !g.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Некорректные данные профиля.");
        p.Profiles = new(p.Profiles, StringComparer.OrdinalIgnoreCase);
        var library = new Dictionary<string, GameTitle>(StringComparer.OrdinalIgnoreCase);
        var paths = p.Games.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, title) in p.Library ?? [])
            if (paths.Contains(path) && title?.Valid() == true) library.TryAdd(path, title);
        foreach (var (path, steam) in p.LegacySteam ?? [])
        {
            if (steam == null || !paths.Contains(path)) continue;
            var title = new GameTitle(GameTitle.Steam, steam.AppId.ToString(), steam.Name);
            if (title.Valid()) library.TryAdd(path, title);
        }
        p.Library = library;
        p.LegacySteam = null;
        p.FilterBackgroundApps();
        if (p.Watched().Length == 0) p.Auto = false;
        return p;
    }
}

public enum Decision { None, Start, Restore }
public sealed class GameWatch
{
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(12);
    public bool OwnsSession { get; private set; }
    DateTimeOffset? absent;
    public Decision Tick(bool playing, bool busy, DateTimeOffset now)
    {
        if (playing)
        {
            absent = null;
            return !busy && !OwnsSession ? Decision.Start : Decision.None;
        }
        if (!OwnsSession) return Decision.None;
        absent ??= now;
        return now - absent >= Grace ? Decision.Restore : Decision.None;
    }
    public void Started() { OwnsSession = true; absent = null; }
    public void Reset() { OwnsSession = false; absent = null; }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeProcessHandle OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, [Out] char[] buffer, ref int length);

    // One snapshot per poll, independent of how many executables were added.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public nuint Heap;
        public uint Module, Threads, Parent, Priority, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")]
    static extern bool ProcessIdToSessionId(uint id, out uint session);

    public static string? Find(IEnumerable<string> paths)
    {
        var games = paths.ToLookup(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
        using var snapshot = CreateToolhelp32Snapshot(2, 0);
        ProcessEntry entry = new() { Size = (uint)Marshal.SizeOf<ProcessEntry>(), Name = "" };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref entry))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        if (!ProcessIdToSessionId((uint)Environment.ProcessId, out var own)) return null;
        do
        {
            if (!games.Contains(entry.Name) || !ProcessIdToSessionId(entry.Id, out var session) || session != own) continue;
            using var handle = OpenProcess(0x1000, false, (int)entry.Id);
            if (handle.IsInvalid) continue;
            char[] buffer = new char[32768];
            int length = buffer.Length;
            if (QueryFullProcessImageName(handle, 0, buffer, ref length))
            {
                var actual = new string(buffer, 0, length);
                var match = games[entry.Name].FirstOrDefault(p => string.Equals(actual, p, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
        } while (Process32NextW(snapshot, ref entry));
        return null;
    }
}
