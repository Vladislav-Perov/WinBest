using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.IO;

namespace WinBest;

public record Sample(double? Cpu, double Ram, double Used, double Total, string Power, int Processes);
public record TaskRow(string Name, int Pid, long Start, double? Cpu, long Memory, bool Window)
{
    internal AppUsage? Usage { get; init; }
    internal int Parent { get; init; }
    internal TaskRow[] Children { get; init; } = [];

    internal static IEnumerable<TaskRow> Group(IEnumerable<TaskRow> selected)
    {
        var rows = selected.ToDictionary(x => x.Pid);
        int Root(TaskRow row)
        {
            while (row.Parent > 4 && rows.TryGetValue(row.Parent, out var parent) &&
                parent.Start > 0 && parent.Start < row.Start &&
                parent.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase)) row = parent;
            return row.Pid;
        }
        foreach (var family in rows.Values.GroupBy(Root))
        {
            var root = rows[family.Key];
            var members = family.ToArray();
            if (members.Length == 1) { yield return root; continue; }
            var disk = members.Where(x => x.Usage?.Read != null).Select(x => x.Usage!).ToArray();
            var engine = members.MaxBy(x => x.Usage?.Engine?.Percent)?.Usage?.Engine;
            yield return root with
            {
                Cpu = members.Any(x => x.Cpu != null) ? members.Sum(x => x.Cpu ?? 0) : null,
                Memory = members.Sum(x => x.Memory),
                Window = false, Children = members,
                Usage = new(root.Pid, root.Start, root.Name, false, engine,
                    disk.Length == 0 ? null : disk.Sum(x => x.Read),
                    disk.Length == 0 ? null : disk.Sum(x => x.Write))
            };
        }
    }
}
public record RunItem(string Name, string Source);

public sealed class PcMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryInfo
    {
        public uint Size, Load;
        public ulong Total, Available, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, Extended;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Battery
    {
        public byte Ac, Flags, Percent, Saver;
        public int Remaining, Full;
    }
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryInfo info);
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out Battery status);
    public static bool OnAC => GetSystemPowerStatus(out var status) && status.Ac == 1;
    [DllImport("psapi.dll")] internal static extern bool EnumProcesses([Out] int[] ids, int bytes, out int returned);
    readonly int[] buffer = new int[4096];
    long previousTotal, previousIdle;
    internal double? ReadCpu()
    {
        double? cpu = null;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            long sum = kernel + user;
            if (previousTotal > 0 && sum > previousTotal)
                cpu = Math.Clamp(100d - 100d * (idle - previousIdle) / (sum - previousTotal), 0, 100);
            previousTotal = sum;
            previousIdle = idle;
        }
        else previousTotal = previousIdle = 0;
        return cpu;
    }

    public Sample Read()
    {
        var cpu = ReadCpu();
        MemoryInfo mem = new() { Size = (uint)Marshal.SizeOf<MemoryInfo>() };
        if (!GlobalMemoryStatusEx(ref mem)) throw new InvalidOperationException("Не удалось получить данные о памяти.");
        string power = GetSystemPowerStatus(out var battery) ? battery.Ac switch
        { 1 => "От сети", 0 => "От батареи", _ => "Нет данных" } : "Нет данных";
        if (battery.Percent <= 100 && (battery.Flags & 128) == 0) power += $"  ·  {battery.Percent}%";
        const double gib = 1024d * 1024 * 1024;
        int count = EnumProcesses(buffer, buffer.Length * 4, out int size) ? size / 4 : 0;
        return new(cpu, 100d * (mem.Total - mem.Available) / mem.Total, (mem.Total - mem.Available) / gib, mem.Total / gib, power, count);
    }

    public static string Processor => (Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
        "ProcessorNameString", "") as string)?.Replace("with Radeon Graphics", "").Trim() ?? "";

    public static string[] Graphics()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        List<string> list = [];
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            if (!int.TryParse(name, out _)) continue;
            using var card = root!.OpenSubKey(name);
            if (card?.GetValue("DriverDesc") is string gpu) list.Add(gpu);
        }
        return list.Distinct().Order().ToArray();
    }

    static readonly int CurrentSession = Session();
    static int Session() { using var self = Process.GetCurrentProcess(); return self.SessionId; }
    record Timing(long Started, double Cpu, long Measured);
    static Dictionary<int, Timing> Times(List<TaskRow>? output = null, Dictionary<int, Timing>? baseline = null, bool windows = true)
    {
        Dictionary<int, Timing> result = [];
        foreach (var p in Process.GetProcesses())
        using (p)
        {
            try
            {
                if (p.Id == 0) continue;
                int id = p.Id;
                var name = p.ProcessName;
                long memory = p.WorkingSet64;
                long started = 0;
                double? cpu = null;
                try
                {
                    started = p.StartTime.ToFileTimeUtc();
                    var now = new Timing(started, p.TotalProcessorTime.TotalSeconds, Stopwatch.GetTimestamp());
                    result[id] = now;
                    if (baseline != null && baseline.TryGetValue(id, out var before) && before.Started == started)
                        cpu = Math.Clamp(100 * (now.Cpu - before.Cpu) / Stopwatch.GetElapsedTime(before.Measured, now.Measured).TotalSeconds
                            / Environment.ProcessorCount, 0, 100);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
                if (output == null) continue;
                bool window = windows && started > 0 && id != Environment.ProcessId && p.MainWindowHandle != 0 &&
                    !name.Equals("explorer", StringComparison.OrdinalIgnoreCase) && p.SessionId == CurrentSession;
                output.Add(new(name, id, started, cpu, memory, window));
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
        }
        return result;
    }

    public static async Task<List<TaskRow>> Measure(int milliseconds = 1050)
    {
        using var tracker = new ProcessTracker(null);
        var clock = Stopwatch.StartNew();
        var before = Times();
        await Task.Delay(milliseconds).ConfigureAwait(false);
        tracker.Sample(clock.Elapsed.TotalSeconds, milliseconds / 1000d + 1);
        List<TaskRow> result = [];
        Times(result, before);
        if (tracker.Activity is { } sample)
        {
            var rows = sample.Rows.ToDictionary(x => (x.Pid, x.Start));
            for (int i = 0; i < result.Count; i++)
            {
                var t = result[i];
                result[i] = t with { Parent = tracker.Parent(t.Pid, t.Start), Usage = rows.GetValueOrDefault((t.Pid, t.Start)) };
            }
        }
        return result;
    }

    public static Func<List<TaskRow>> StartCpuSample()
    {
        var before = Times();
        return () =>
        {
            List<TaskRow> result = [];
            Times(result, before, false);
            return result;
        };
    }

    public static void AskToClose(TaskRow row)
    {
        using var p = Process.GetProcessById(row.Pid);
        if (!row.Window || p.StartTime.ToFileTimeUtc() != row.Start || p.ProcessName != row.Name || p.MainWindowHandle == 0 ||
            !p.CloseMainWindow()) throw new InvalidOperationException("Окно уже закрыто или запрос отклонён.");
    }

    public static List<RunItem> Startup()
    {
        List<RunItem> items = [];
        foreach (var (root, source) in new[] { (Registry.CurrentUser, "Пользователь"), (Registry.LocalMachine, "Все пользователи") })
        foreach (var key in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" })
        {
            using var run = root.OpenSubKey(key);
            foreach (var name in run?.GetValueNames() ?? []) items.Add(new(name, source + " · Run"));
        }
        foreach (var folder in new[] { Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup })
        {
            string path = Environment.GetFolderPath(folder);
            if (Directory.Exists(path))
                foreach (var file in Directory.EnumerateFiles(path).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                    items.Add(new(Path.GetFileNameWithoutExtension(file), "Папка автозагрузки"));
        }
        return items.Distinct().OrderBy(i => i.Name).ToList();
    }
}
