using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace WinBest;

// Sample cumulative process times without requesting process memory access.
internal sealed class ProcessTracker : IDisposable
{
    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(SafeProcessHandle p, out long born, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(SafeProcessHandle p, uint flags, [Out] char[] buffer, ref int length);
    readonly int[] ids = new int[4096];
    readonly char[] chars = new char[1024];
    readonly string? game;
    readonly DeviceCounters devices = new();
    readonly DiskCounters disks = new();
    Dictionary<(int, long), DiskBytes>? previousDisk;
    internal ProcessActivity? Activity { get; private set; }
    internal Dictionary<string,double> Cores => devices.Cores;
    internal int Parent(int pid, long start) => previousDisk?.GetValueOrDefault((pid, start)).Parent ?? 0;
    public void Dispose() => devices.Dispose();
    Dictionary<(int,long),long> previous = [];
    readonly HashSet<(int, long)> gameInstances = [];
    double last;
    public ProcessTracker(string? path) { game = path; Sample(0); }
    public CpuGroup? Sample(double now, double maxInterval = 2)
    {
        Activity = null;
        var disk = disks.Read();
        var (engines, latency) = now == 0 ? (null, null) : devices.Sample();
        var gpuPids = engines?.Select(e => e.Pid).ToHashSet();
        Dictionary<int, AppUsage> apps = [];
        bool diskAvailable = false;
        if (!PcMonitor.EnumProcesses(ids, ids.Length * 4, out int bytes))
        {
            previous.Clear();
            previousDisk = null;
            last = now;
            return null;
        }
        var current = new Dictionary<(int,long),long>();
        CpuGroup? best = null;
        for (int i = 0; i < bytes/4; i++)
        {
            int id = ids[i];
            if (id <= 4 || id == Environment.ProcessId) continue;
            using var p = OpenProcess(0x1000, false, id);
            if (p.IsInvalid || !GetProcessTimes(p, out var created, out _, out var kernel, out var user)) continue;
            current[(id,created)] = kernel + user;
            var key = (id, created);
            if (now <= last || !previous.TryGetValue(key, out long old))
            {
                if (game != null)
                {
                    int size = chars.Length;
                    if (QueryFullProcessImageName(p, 0, chars, ref size) &&
                        chars.AsSpan(0, size).Equals(game.AsSpan(), StringComparison.OrdinalIgnoreCase))
                        gameInstances.Add(key);
                }
                continue;
            }
            double percent = 100d * (kernel + user - old) / TimeSpan.TicksPerSecond / (now - last) / Environment.ProcessorCount;
            (double? read, double? write) = (null, null);
            if (previousDisk != null && disk != null && previousDisk.TryGetValue(key, out var a) && disk.TryGetValue(key, out var b))
                (read, write) = ProcessActivity.Rates(a, b, now - last, maxInterval);
            diskAvailable |= read.HasValue;
            if (percent <= (best?.Percent ?? 1) && !(read > 0 || write > 0) && gpuPids?.Contains(id) != true && !gameInstances.Contains(key)) continue;
            int length = chars.Length;
            if (!QueryFullProcessImageName(p, 0, chars, ref length)) continue;
            string full = new(chars, 0, length);
            string name = Path.GetFileNameWithoutExtension(full);
            bool playing = string.Equals(full, game, StringComparison.OrdinalIgnoreCase);
            if (!playing && percent > (best?.Percent ?? 1)) best = new(name, percent);
            apps[id] = new(id, created, name, playing, null, read, write);
        }
        if (now - last >= .25 && now - last <= maxInterval)
            Activity = ProcessActivity.Build(last, apps, engines, diskAvailable, latency);
        gameInstances.RemoveWhere(k => !current.ContainsKey(k));
        previousDisk = disk;
        previous = current; last = now;
        return best;
    }
}

public record FrameSpike(double At, double Duration, double? Busy);
public record SpikeReport(string Alignment, string Summary, string[] Details);

public static class FrameAnalysis
{
    // One worst frame per one-second interval. Avoid treating steady low FPS as a series of hitches.
    public static FrameSpike[] Detect(IReadOnlyList<double> frames, List<double?> work, double median)
    {
        double seconds = 0, threshold = Math.Max(1000d / 30, median * 1.8);
        var spikes = new List<FrameSpike>();
        for (int i = 0; i < frames.Count; i++)
        {
            seconds += frames[i] / 1000;
            if (frames[i] <= threshold) continue;
            var spike = new FrameSpike(seconds, frames[i], work.Count == frames.Count ? work[i] : null);
            if (spikes.Count > 0 && Math.Floor(spikes[^1].At) == Math.Floor(seconds))
            {
                if (spikes[^1].Duration < spike.Duration) spikes[^1] = spike;
            }
            else spikes.Add(spike);
        }
        return spikes.OrderByDescending(s => s.Duration).Take(100).ToArray();
    }

    internal static double? Offset(Benchmark run, Capture? capture, out string sync)
    {
        double? offset = null;
        sync = "Без синхронной записи датчиков. Оценка по интервалам кадров.";
        if (capture?.GameExe is string game && capture.Points.Length > 0 &&
            string.Equals(Path.GetFileName(game), Path.GetFileName(run.Game), StringComparison.OrdinalIgnoreCase))
        {
            if (run.ProcessId is int pid)
            {
                var games = capture.Points.SelectMany(p => p.Activity?.Rows ?? []).Where(r => r.Game).ToArray();
                if (games.Length > 0 && !games.Any(g => g.Pid == pid)) return null;
            }
            double length = capture.Points[^1].Seconds;
            double saved = (run.Saved - capture.Start).TotalSeconds;
            if (run.Skipped == 0 && run.FirstCounter is double counter && capture.CounterStart > 0 && saved >= 0 && saved <= length + 15 &&
                counter >= capture.CounterStart - 1 && counter + run.Seconds <= capture.CounterStart + length + 1)
            {
                offset = counter - capture.CounterStart;
                sync = "Сопоставление по счётчику QPC. Шаг датчиков около 1 с.";
            }
            else if (run.Metric == "Cyberpunk" && saved >= run.Seconds && saved <= length + 1 && run.Skipped == 0)
            {
                offset = saved - run.Seconds;
                sync = "Примерное совпадение по времени сохранения frames.csv. Запись файла могла запоздать.";
            }
        }

        return offset;
    }

    public static SpikeReport Explain(Benchmark run, Capture? capture)
    {
        double? offset = Offset(run, capture, out var sync);
        string Describe(FrameSpike spike)
        {
            List<string> clues = [];
            if (spike.Busy is double gpuMs && gpuMs >= spike.Duration * .9)
                clues.Add($"работа GPU {gpuMs:F1} мс — проверьте масштаб рендера");
            if (offset.HasValue && capture != null)
            {
                double t = offset.Value + spike.At;
                var point = capture.Points.FirstOrDefault(x => x.Seconds >= t && x.Seconds - t <= 1.2);
                if (point != null)
                {
                    if (run.Skipped == 0 && point.Activity is { } activity && t >= activity.From)
                    {
                        var signals = activity.Clues(run.ProcessId).ToArray();
                        if (signals.Length != 0)
                            clues.Add($"Замер {activity.From:F1}–{point.Seconds:F1} с · " + string.Join(". ", signals));
                    }
                    if (!point.Ac) clues.Add("питание от сети не подтверждено");
                    if (point.Gpu is { Used: double used, Total: double total } && total > 0 && used >= .93 * total)
                        clues.Add($"VRAM {100*used/total:F0}% — проверьте текстуры");
                    if (point.System.Ram >= 90) clues.Add($"ОЗУ {point.System.Ram:F0}% — проверьте расход памяти");
                    if (point.Leader is { Percent: >= 5 } other)
                        clues.Add($"{other.Name} занял {other.Percent:F1}% ЦП — повторите без фоновой задачи");
                    if (point.System.Cpu < 85 && point.Cores.Count > 0 && point.Cores.MaxBy(x => x.Value) is { Value: >= 95 } core)
                        clues.Add($"логический ЦП {core.Key} занят на {core.Value:F0}% при общей загрузке {point.System.Cpu:F0}%. Проверьте нагрузку на отдельный поток");
                    if (point.System.Cpu >= 85) clues.Add($"ЦП {point.System.Cpu:F0}% — проверьте нагрузку на процессор");
                    if (point.Gpu is { Load: >= 95 } g)
                    {
                        var earlier = capture.Points.Where(x => x.Seconds < t && x.Seconds > t - 12 && x.Gpu is { Load: >= 90, Clock: > 0 }).ToList();
                        if (earlier.Count >= 3 && g.Clock < earlier.Average(x => x.Gpu!.Clock!.Value) * .85)
                            clues.Add($"частота GPU упала до {g.Clock} МГц под нагрузкой — проверьте питание и охлаждение");
                        else if (spike.Busy == null && point.Activity?.Competitor == null) clues.Add($"GPU {g.Load}% — проверьте эффекты и масштаб рендера");
                    }
                }
            }
            string description = clues.Count == 0 ? "Недостаточно данных о причине. Повторите ту же сцену после прогрева." : string.Join(". ", clues);
            return $"{spike.At:F1} с   ·   {spike.Duration:F1} мс   ·   {description}";
        }

        string summary = run.Spikes.Length > 0 ?
            $"Худший кадр {run.Spikes[0].Duration:F1} мс при медиане {run.MedianMs:F1} мс. Возможные причины требуют проверки." :
            $"Резких пиков не обнаружено. Медиана {run.MedianMs:F1} мс.";
        if (offset.HasValue && capture != null)
        {
            foreach (var line in ResourceReport.Recurrence(capture, run, offset.Value))
                summary += "\n" + line;
        }
        return new(sync, summary, run.Spikes.Take(5).OrderBy(s => s.At).Select(Describe).ToArray());
    }

    public static Benchmark? FindRun(Capture capture, string? folder = null)
    {
        if (!Cyberpunk.IsGame(capture.GameExe) || capture.Points.Length == 0) return null;
        var files = Cyberpunk.Runs(folder).Where(f =>
        {
            double time = (File.GetLastWriteTimeUtc(f) - capture.Start.UtcDateTime).TotalSeconds;
            return time >= 0 && time <= capture.Points[^1].Seconds + 1;
        }).ToArray();
        if (files.Length != 1) return null;
        var result = Benchmark.Read(files[0]);
        return result.Metric == "Cyberpunk" ? result : null;
    }
}
