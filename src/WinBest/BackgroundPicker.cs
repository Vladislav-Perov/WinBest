using System.IO;

namespace WinBest;

internal sealed record BackgroundChoice(string Path, double Cpu, long Memory, bool Sustained, double? LastCapture)
{
    internal string Summary => $"ЦП {Cpu:F1}%   ·   {Memory / 1048576d:N0} МиБ" +
        (Sustained ? "   ·   Устойчивая нагрузка" : "") +
        (LastCapture is double past ? $"   ·   В отчёте по имени {past:F1}%" : "");
}

internal static class BackgroundPicker
{
    // A name in a diagnostic report is a hint only, never permission to act on a process.
    internal static string? Suggest(Capture data, IEnumerable<string> games)
    {
        if (data.Points.Length < 10) return null;
        var matches = data.Points.Where(p => p.System.Cpu >= BackgroundSession.HighCpu &&
                p.Leader is { Percent: >= BackgroundSession.Busy })
            .GroupBy(p => p.Leader!.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= 3 && BackgroundPolicy.EligibleName(g.Key, games))
            .OrderByDescending(g => g.Count()).FirstOrDefault();
        return matches == null ? null :
            $"В {matches.Count()} из {data.Points.Length} замеров при загрузке ЦП от 75% больше всего среди других процессов занимал {matches.Key}. " +
            "Проверьте его в списке окон и сравните одну сцену с правилом и без него.";
    }

    internal static async Task<BackgroundChoice[]> Measure(string[] games, Capture? capture, CancellationToken token)
    {
        var meter = new PcMonitor();
        BackgroundSample Read()
        {
            token.ThrowIfCancellationRequested();
            var sample = BackgroundSample.Read(meter, null, games);
            int focus = BackgroundPolicy.ForegroundPid();
            sample.Windows.RemoveAll(w => w.Target.Pid == focus);
            return sample;
        }
        var a = Read();
        await Task.Delay(TimeSpan.FromSeconds(BackgroundSession.Interval), token);
        var b = Read();
        await Task.Delay(TimeSpan.FromSeconds(BackgroundSession.Interval), token);
        return Rank(a, b, Read(), Environment.ProcessorCount, capture);
    }

    internal static BackgroundChoice[] Rank(BackgroundSample a, BackgroundSample b, BackgroundSample c,
        int processors, Capture? capture)
    {
        var first = b.Rates(a, processors);
        var second = c.Rates(b, processors);
        var choices = new List<BackgroundChoice>();
        foreach (var row in c.Windows)
        {
            if (!first.TryGetValue(row.Target, out var one) || !second.TryGetValue(row.Target, out var two)) continue;
            var path = row.Target.Path;
            double? earlier = capture?.OtherProcesses.FirstOrDefault(g =>
                g.Name.Equals(Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase))?.Percent;
            double mean = (one * (b.Time - a.Time) + two * (c.Time - b.Time)) / (c.Time - a.Time);
            choices.Add(new(path, mean, row.Memory, Math.Min(one, two) >= BackgroundSession.Busy, earlier));
        }
        // A rule is for one EXE path. Present its busiest eligible window, not all browser subprocesses.
        return choices.OrderByDescending(c => c.Sustained).ThenByDescending(c => c.Cpu).ThenByDescending(c => c.Memory)
            .DistinctBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
