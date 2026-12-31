using System.Diagnostics;
using System.IO;

namespace WinBest;

internal sealed record BackgroundSample(double Time, double? Cpu, List<WindowLoad> Windows)
{
    internal static BackgroundSample Read(PcMonitor monitor, string[]? paths, string[]? games = null)
    {
        var windows = BackgroundPolicy.Scan(paths, games);
        return new(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, monitor.ReadCpu(), windows);
    }

    internal Dictionary<BackgroundWindow, double> Rates(BackgroundSample? previous, int processors)
    {
        Dictionary<BackgroundWindow, double> rates = [];
        if (previous == null || processors < 1) return rates;
        double elapsed = Time - previous.Time;
        if (elapsed is < 2 or > 9 || !double.IsFinite(elapsed)) return rates;
        var before = previous.Windows.ToDictionary(w => w.Target);
        foreach (var window in Windows)
            if (before.TryGetValue(window.Target, out var first))
            {
                double percent = 100 * (window.CpuSeconds - first.CpuSeconds) / elapsed / processors;
                if (double.IsFinite(percent) && percent >= 0) rates.Add(window.Target, Math.Min(100, percent));
            }
        return rates;
    }
}

internal sealed class BackgroundSession(Profile profile)
{
    internal const int Interval = 3, HighCpu = 75, LowCpu = 60, Busy = 2, Quiet = 1;
    internal const string Rule = "Снизить приоритет при нагрузке приложения от 2% и общей от 75% ЦП за два замера";
    BackgroundSample? previous;
    readonly HashSet<BackgroundWindow> adjusted = [], overridden = [];
    HashSet<BackgroundWindow> busy = [], quiet = [];
    readonly Queue<string> events = new();
    internal int Count => adjusted.Count;
    internal int Changes { get; private set; }
    internal double? Cpu => previous?.Cpu;
    internal string History => string.Join("\n", events.Reverse());
    internal bool Owns(string path) => adjusted.Any(w => StringComparer.OrdinalIgnoreCase.Equals(w.Path, path));

    void Log(BackgroundWindow target, string reason)
    {
        if (events.Count == 8) events.Dequeue();
        events.Enqueue($"{DateTime.Now:HH:mm:ss}   {Path.GetFileName(target.Path)}   ·   {reason}");
    }

    void Release(BackgroundWindow target, string reason)
    {
        profile.Release(target);
        adjusted.Remove(target);
        quiet.Remove(target);
        Log(target, reason);
    }

    internal void Focus(int pid)
    {
        if (pid <= 0) return;
        busy.RemoveWhere(w => w.Pid == pid);
        previous?.Windows.RemoveAll(w => w.Target.Pid == pid);
        foreach (var target in adjusted.Where(w => w.Pid == pid).ToArray())
            Release(target, "Обычный приоритет · окно в фокусе");
    }

    internal void Update(BackgroundSample sample, int foreground, int processors)
    {
        Focus(foreground);
        var rates = sample.Rates(previous, processors);
        previous = sample;
        sample.Windows.RemoveAll(w => w.Target.Pid == foreground);
        var current = sample.Windows.ToDictionary(w => w.Target);
        HashSet<BackgroundWindow> hot = [], cool = [];
        foreach (var target in adjusted.ToArray())
        {
            if (!current.TryGetValue(target, out var row))
                Release(target, "Окно больше не отслеживается");
            else if (row.Priority != ProcessPriorityClass.BelowNormal)
            {
                overridden.Add(target);
                Release(target, "Приоритет изменён извне · правило приостановлено");
            }
            else if (sample.Cpu == null || !rates.TryGetValue(target, out var cpu))
                Release(target, "Обычный приоритет · нет свежих данных");
            else if (sample.Cpu < LowCpu || cpu < Quiet)
            {
                if (quiet.Contains(target)) Release(target, "Обычный приоритет · нагрузка снизилась");
                else cool.Add(target);
            }
        }
        foreach (var row in sample.Windows)
        {
            var target = row.Target;
            if (row.Priority != ProcessPriorityClass.Normal || adjusted.Contains(target) || overridden.Contains(target) ||
                sample.Cpu is not >= HighCpu || !rates.TryGetValue(target, out var cpu) || cpu < Busy) continue;
            if (!busy.Contains(target)) { hot.Add(target); continue; }
            if (!profile.Lower(target)) continue;
            adjusted.Add(target);
            Changes++;
            Log(target, $"Ниже обычного · приложение {cpu:F1}% ЦП, всего {sample.Cpu:F0}%");
        }
        busy = hot;
        quiet = cool;
    }
}
