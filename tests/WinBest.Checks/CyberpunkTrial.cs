using System.IO;
using System.Text;
using System.Text.Json;

namespace WinBest;

internal static class CyberpunkTrial
{
    internal static async Task Record(string path)
    {
        if (!File.Exists(path) || !Cyberpunk.IsGame(path)) throw new ArgumentException("Укажите полный путь к Cyberpunk2077.exe");
        string folder = Path.Combine("artifacts", "trial-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(folder);
        var ready = Path.Combine(folder, "recording.txt");
        Console.WriteLine(Path.GetFullPath(folder));
        var data = await Capture.Run("Cyberpunk 2077", true, 600, null, default, path, true, sample =>
        {
            if (!File.Exists(ready)) File.WriteAllText(ready, DateTimeOffset.Now.ToString("O"));
        });
        data.Export(Path.Combine(folder, "sensors.csv"));
        ResourceReport.Export(data, Path.Combine(folder, "processes.csv"));
        var run = FrameAnalysis.FindRun(data);
        if (run == null) { Console.WriteLine("No single new benchmark. Saved sensor data."); return; }
        var diagnosis = FrameAnalysis.Explain(run, data);
        var offset = FrameAnalysis.Offset(run, data, out var sync);
        var scene = data.Points.Where(p => p.Seconds > offset && p.Seconds <= offset + run.Seconds).ToArray();
        var report = new StringBuilder();
        report.AppendLine($"Кадров {run.Count}, пропущено {run.Skipped}, длительность {run.Seconds:F2} с");
        report.AppendLine($"FPS {run.Average:F2}, 1% low {run.Low:F2}, P99 {run.P99:F2} мс, кадров > 50 мс {run.Hitches}");
        report.AppendLine(sync);
        report.AppendLine(diagnosis.Summary);
        foreach (var detail in diagnosis.Details) report.AppendLine(detail);
        if (scene.Length > 0)
        {
            report.AppendLine($"Отсчётов {scene.Length}, игра видна {scene.Count(p => p.Activity?.Rows.Any(x => x.Game) == true)}, от сети {scene.Count(x => x.Ac)}");
            report.AppendLine($"ЦП среднее {scene.Average(p => p.System.Cpu):F1}%, пик {scene.Max(p => p.System.Cpu):F1}%, ОЗУ пик {scene.Max(p => p.System.Ram):F1}%");
            report.AppendLine($"GPU среднее {scene.Average(p => (double?)p.Gpu?.Load):F1}%, температура до {scene.Max(p => p.Gpu?.Temperature)} °C, частота в среднем {scene.Average(p => (double?)p.Gpu?.Clock):F0} МГц, VRAM до {scene.Max(p => p.Gpu?.Used):F0} МиБ");
            report.AppendLine($"Интервалов с отдельным ЦП от 95% — {scene.Count(p => p.Cores.Values.Any(x => x >= 95))}, с конкуренцией GPU — {scene.Count(p => p.Activity?.Competitor != null)}, с задержкой диска — {scene.Count(p => p.Activity?.DiskLeader != null)}");
        }
        File.WriteAllText(Path.Combine(folder, "report.txt"), report.ToString());
        File.WriteAllText(Path.Combine(folder, "benchmark.json"), JsonSerializer.Serialize(run));
        Console.WriteLine(report.ToString());
    }
}
