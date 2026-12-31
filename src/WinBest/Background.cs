using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace WinBest;

public record BackgroundWindow(int Pid, long Start, string Path);
public record WindowLoad(BackgroundWindow Target, double CpuSeconds, long Memory = 0, ProcessPriorityClass Priority = ProcessPriorityClass.Normal);
public interface IWindowPriorities
{
    bool Lower(BackgroundWindow target);
    void Restore(BackgroundWindow target);
}

public sealed class BackgroundPolicy : IWindowPriorities
{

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
    static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "discordptb","teamspeak","ts3client_win64","ts3client_win32","mumble","obs64","obs32","streamlabs obs",
        "gamebar","gamebarftserver","audiodg","nvidia overlay","radeonsoftware","eadesktop","battle.net","upc",
        "msmpengcp","mssense","nissrv","avp","avpui","avastui","avgui","ekrn","mbamservice","securityhealthhost"
    };
    public static bool Allowed(string path, IEnumerable<string> games) =>
        !Protected.Contains(Path.GetFileNameWithoutExtension(path) ?? "") && ValidTarget(path, games);

    internal static bool EligibleName(string name, IEnumerable<string> games) =>
        !Protected.Contains(name) && !Excluded.Contains(name) &&
        !games.Any(game => name.Equals(Path.GetFileNameWithoutExtension(game), StringComparison.OrdinalIgnoreCase));

    static bool ValidTarget(string path, IEnumerable<string> games)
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
    // A single snapshot for all rules. Only the on-demand picker reads paths of other windows.
    internal static List<WindowLoad> Scan(string[]? paths, string[]? games = null)
    {
        var result = new List<WindowLoad>();
        var names = paths?.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var self = Process.GetCurrentProcess();
        int session = self.SessionId;
        foreach (var process in Process.GetProcesses())
        using (process)
        {
            try
            {
                if (process.Id == 0 || process.Id == Environment.ProcessId || names?.Contains(process.ProcessName) == false ||
                    process.SessionId != session || process.MainWindowHandle == 0 ||
                    process.MainModule?.FileName is not string file || paths?.Contains(file, StringComparer.OrdinalIgnoreCase) == false ||
                    !Allowed(file, games ?? [])) continue;
                var priority = process.PriorityClass;
                if (paths == null && priority != ProcessPriorityClass.Normal) continue;
                result.Add(new(new(process.Id, process.StartTime.ToUniversalTime().Ticks, file),
                    process.TotalProcessorTime.TotalSeconds, process.WorkingSet64, priority));
            }
            catch (Exception ex) when (Transient(ex)) { }
        }
        return result;
    }

    static bool Change(BackgroundWindow target, bool undo)
    {
        if (!(undo ? ValidTarget(target.Path, []) : Allowed(target.Path, []))) throw new InvalidDataException("Недопустимый путь фонового приложения.");
        try
        {
            using var self = Process.GetCurrentProcess();
            using var process = Process.GetProcessById(target.Pid);
            if (process.Id == self.Id || process.SessionId != self.SessionId || process.StartTime.ToUniversalTime().Ticks != target.Start ||
                !string.Equals(process.MainModule?.FileName, target.Path, StringComparison.OrdinalIgnoreCase)) return false;
            if (!undo && (process.MainWindowHandle == 0 || process.Id == ForegroundPid())) return false;
            var expected = undo ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
            var next = undo ? ProcessPriorityClass.Normal : ProcessPriorityClass.BelowNormal;
            if (process.PriorityClass != expected) return false;
            process.PriorityClass = next;
            process.Refresh();
            if (process.PriorityClass != next) throw new IOException("Не удалось проверить приоритет " + process.ProcessName);
            return true;
        }
        catch (ArgumentException) { } // PID no longer present
        catch (InvalidOperationException) when (!StillRunning(target)) { }
        return false;
    }
    static bool StillRunning(BackgroundWindow target)
    {
        try { using var p = Process.GetProcessById(target.Pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }
    public bool Lower(BackgroundWindow target) => Change(target, false);
    public void Restore(BackgroundWindow target) => Change(target, true);
}
