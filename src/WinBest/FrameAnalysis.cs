using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace WinBest;

// Sample cumulative process times without requesting process memory access.
internal sealed class CpuTracker
{
    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(SafeProcessHandle p, out long born, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(SafeProcessHandle p, uint flags, [Out] char[] buffer, ref int length);
    readonly int[] ids = new int[4096];
    readonly char[] chars = new char[1024];
    readonly string? game;
    Dictionary<(int,long),long> previous = [];
    double last;
    public CpuTracker(string? path) { game = Path.GetFileNameWithoutExtension(path); Sample(0); }
    public CpuGroup? Sample(double now)
    {
        if (!PcMonitor.EnumProcesses(ids, ids.Length * 4, out int bytes)) return null;
        var current = new Dictionary<(int,long),long>();
        CpuGroup? best = null;
        for (int i = 0; i < bytes/4; i++)
        {
            int id = ids[i];
            if (id <= 4 || id == Environment.ProcessId) continue;
            using var p = OpenProcess(0x1000, false, id);
            if (p.IsInvalid || !GetProcessTimes(p, out var created, out _, out var kernel, out var user)) continue;
            current[(id,created)] = kernel + user;
            if (now <= last || !previous.TryGetValue((id,created), out long old)) continue;
            double percent = 100d * (kernel + user - old) / TimeSpan.TicksPerSecond / (now - last) / Environment.ProcessorCount;
            if (percent <= (best?.Percent ?? 1)) continue;
            int length = chars.Length;
            if (!QueryFullProcessImageName(p, 0, chars, ref length)) continue;
            string name = Path.GetFileNameWithoutExtension(new string(chars,0,length));
            if (!string.Equals(name, game, StringComparison.OrdinalIgnoreCase)) best = new(name, percent);
        }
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

    public static SpikeReport Explain(Benchmark run, Capture? capture)
    {
        double? offset = null;
        string sync = "Без синхронной записи датчиков. Оценка по интервалам кадров.";
        if (capture?.GameExe is string game && capture.Points.Length > 0 &&
            string.Equals(Path.GetFileName(game), Path.GetFileName(run.Game), StringComparison.OrdinalIgnoreCase))
        {
            double length = capture.Points[^1].Seconds;
            double saved = (run.Saved - capture.Start).TotalSeconds;
            if (run.FirstCounter is double counter && capture.CounterStart > 0 && saved >= 0 && saved <= length + 15 &&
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

        string Describe(FrameSpike spike)
        {
            List<string> clues = [];
            if (spike.Busy is double gpuMs && gpuMs >= spike.Duration * .9)
                clues.Add($"работа GPU {gpuMs:F1} мс — проверьте масштаб рендера");
            if (offset.HasValue && capture != null)
            {
                double t = offset.Value + spike.At;
                var point = capture.Points.Where(x => x.Seconds >= t - .1 && x.Seconds <= t + 1.2).MinBy(x => Math.Abs(x.Seconds - t - .45));
                if (point != null)
                {
                    if (!point.Ac) clues.Add("питание от сети не подтверждено");
                    if (point.Gpu is { Used: double used, Total: double total } && total > 0 && used >= .93 * total)
                        clues.Add($"VRAM {100*used/total:F0}% — проверьте текстуры");
                    if (point.System.Ram >= 90) clues.Add($"ОЗУ {point.System.Ram:F0}% — проверьте расход памяти");
                    if (point.Leader is { Percent: >= 5 } other)
                        clues.Add($"{other.Name} занял {other.Percent:F1}% ЦП — повторите без фоновой задачи");
                    if (point.System.Cpu >= 85) clues.Add($"ЦП {point.System.Cpu:F0}% — проверьте нагрузку на процессор");
                    if (point.Gpu is { Load: >= 95 } g)
                    {
                        var earlier = capture.Points.Where(x => x.Seconds < t && x.Seconds > t - 12 && x.Gpu is { Load: >= 90, Clock: > 0 }).ToList();
                        if (earlier.Count >= 3 && g.Clock < earlier.Average(x => x.Gpu!.Clock!.Value) * .85)
                            clues.Add($"частота GPU упала до {g.Clock} МГц под нагрузкой — проверьте питание и охлаждение");
                        else if (spike.Busy == null) clues.Add($"GPU {g.Load}% — проверьте эффекты и масштаб рендера");
                    }
                }
            }
            string description = clues.Count == 0 ? "Недостаточно данных о причине. Повторите ту же сцену после прогрева." : string.Join(". ", clues);
            return $"{spike.At:F1} с   ·   {spike.Duration:F1} мс   ·   {description}";
        }

        string summary = run.Spikes.Length > 0 ?
            $"Худший кадр {run.Spikes[0].Duration:F1} мс при медиане {run.MedianMs:F1} мс. Возможные причины требуют проверки." :
            $"Резких пиков не обнаружено. Медиана {run.MedianMs:F1} мс.";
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
