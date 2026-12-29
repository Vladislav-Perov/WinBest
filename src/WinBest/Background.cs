using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace WinBest;

public record BackgroundWindow(int Pid, long Start, string Path);
public record WindowLoad(BackgroundWindow Target, double CpuSeconds);
public interface IWindowPriorities
{
    void Lower(BackgroundWindow target);
    void Restore(BackgroundWindow target);
}

public sealed class BackgroundPolicy : IWindowPriorities
{
    public const double Threshold = 2;
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int pid);
    internal static int ForegroundPid()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return pid;
    }
    static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "winbest","explorer","dwm","taskmgr","msmpeng","steam","steamwebhelper","discord","discordcanary",
        "epicgameslauncher","goggalaxy","galaxyclient","nvcontainer","nvidia share","nvdisplay.container",
        "easyanticheat","easyanticheat_eos","beservice","vgc","riotclientservices","system","csrss","services",
        "winlogon","securityhealthsystray","securityhealthservice","smss","lsass","svchost","sihost","fontdrvhost",
        "searchhost","startmenuexperiencehost","applicationframehost","shellexperiencehost","conhost","runtimebroker"
    };
    public static bool Allowed(string path, IEnumerable<string> games)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
            !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        string file = Path.GetFullPath(path);
        string name = Path.GetFileNameWithoutExtension(file);
        return !Excluded.Contains(name) && !string.Equals(Environment.ProcessPath, file, StringComparison.OrdinalIgnoreCase)
            && !file.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\", StringComparison.OrdinalIgnoreCase)
            && !games.Any(game => string.Equals(Path.GetFileName(game), Path.GetFileName(file), StringComparison.OrdinalIgnoreCase));
    }

    static bool Transient(Exception ex) => ex is Win32Exception or InvalidOperationException or NotSupportedException or ArgumentException;
    public static List<WindowLoad> Scan(string[] paths)
    {
        var result = new List<WindowLoad>();
        using var self = Process.GetCurrentProcess();
        foreach (var group in paths.GroupBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase))
        foreach (var process in Process.GetProcessesByName(group.Key))
        using (process)
        {
            try
            {
                if (process.Id == Environment.ProcessId || process.SessionId != self.SessionId || process.MainWindowHandle == 0 ||
                    process.PriorityClass != ProcessPriorityClass.Normal || process.MainModule?.FileName is not string file ||
                    !group.Contains(file, StringComparer.OrdinalIgnoreCase)) continue;
                result.Add(new(new(process.Id, process.StartTime.ToUniversalTime().Ticks, file), process.TotalProcessorTime.TotalSeconds));
            }
            catch (Exception ex) when (Transient(ex)) { }
        }
        return result;
    }

    public static IEnumerable<BackgroundWindow> Busy(List<WindowLoad> before, List<WindowLoad> after, double interval, int processors)
    {
        if (interval < 2 || interval > 30 || processors < 1) yield break;
        foreach (var item in after)
        {
            var previous = before.FirstOrDefault(b => b.Target == item.Target);
            if (previous != null && 100 * (item.CpuSeconds - previous.CpuSeconds) / interval / processors >= Threshold)
                yield return item.Target;
        }
    }

    static void Change(BackgroundWindow target, bool undo)
    {
        if (!Allowed(target.Path, [])) throw new InvalidDataException("Недопустимый путь фонового приложения.");
        try
        {
            using var self = Process.GetCurrentProcess();
            using var process = Process.GetProcessById(target.Pid);
            if (process.Id == self.Id || process.SessionId != self.SessionId || process.StartTime.ToUniversalTime().Ticks != target.Start ||
                !string.Equals(process.MainModule?.FileName, target.Path, StringComparison.OrdinalIgnoreCase)) return;
            if (!undo && (process.MainWindowHandle == 0 || process.Id == ForegroundPid())) return;
            var expected = undo ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
            var next = undo ? ProcessPriorityClass.Normal : ProcessPriorityClass.BelowNormal;
            if (process.PriorityClass != expected) return;
            process.PriorityClass = next;
            process.Refresh();
            if (process.PriorityClass != next) throw new IOException("Не удалось проверить приоритет " + process.ProcessName);
        }
        catch (ArgumentException) { } // PID no longer present
        catch (InvalidOperationException) when (!StillRunning(target)) { }
    }
    static bool StillRunning(BackgroundWindow target)
    {
        try { using var p = Process.GetProcessById(target.Pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }
    public void Lower(BackgroundWindow target) => Change(target, false);
    public void Restore(BackgroundWindow target) => Change(target, true);
}

