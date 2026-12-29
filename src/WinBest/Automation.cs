
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinBest;

public sealed class GameProfile
{
    public List<string> Effects { get; set; } = [];
    public bool BoostAC { get; set; }
    public bool Smooth { get; set; }
    public List<string> BackgroundApps { get; set; } = [];
    public bool Diagnose { get; set; }
    public bool Enabled => BoostAC || Effects.Count != 0 || BackgroundApps.Count > 0 || Diagnose;
    public string Goal => Smooth ? "Ровное время кадра" : "Максимум FPS";
}

public sealed class Preferences
{
    public Dictionary<string, GameProfile> Profiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public GameProfile For(string game) => Profiles.TryGetValue(game, out var item) ? item : new() { Effects = [.. Effects] };
    public string[] Watched() => Games.Where(g => For(g).Enabled).ToArray();
    public List<string> Games { get; set; } = [];
    public List<string> Effects { get; set; } = Effect.All.Select(e => e.Id).ToList();
    public bool Auto { get; set; }
    public static string FilePath => Path.Combine(Storage.Folder, "preferences.json");
    public static Preferences Load(string? file = null)
    {
        file ??= FilePath;
        if (!File.Exists(file)) return new();
        var p = System.Text.Json.JsonSerializer.Deserialize<Preferences>(File.ReadAllText(file));
        if (p?.Effects == null || p.Games == null || p.Effects.Any(id => !Effect.All.Any(e => e.Id == id))
            || p.Profiles == null || p.Profiles.Any(pair => !p.Games.Contains(pair.Key, StringComparer.OrdinalIgnoreCase)
                || pair.Value?.Effects == null || pair.Value.BackgroundApps == null || pair.Value.Effects.Any(id => !Effect.All.Any(e => e.Id == id)))
            || p.Games.Any(g => !Path.IsPathFullyQualified(g) || !g.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Некорректные данные профиля.");
        p.Profiles = new(p.Profiles, StringComparer.OrdinalIgnoreCase);
        foreach (var item in p.Profiles.Values) item.BackgroundApps.RemoveAll(path => !BackgroundPolicy.Allowed(path, p.Games));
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

