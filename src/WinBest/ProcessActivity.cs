using System.IO;
using System.Text;

namespace WinBest;

internal sealed record AppUsage(int Pid, long Start, string Name, bool Game, EngineLoad? Engine, double? Read, double? Write)
{
    internal double Transfer => (Read ?? 0) + (Write ?? 0);
    internal string Label => Game ? $"Игра · {Name}" : $"{Name} · PID {Pid}";
}

internal sealed record ProcessActivity(double From, bool HasGpu, bool HasDisk, double? LatencyMs,
    AppUsage[] Rows, AppUsage? Competitor)
{
    internal static (double? Read, double? Write) Rates(DiskBytes? before, DiskBytes? after, double interval, double maxInterval = 2)
    {
        if (before is not { } a || after is not { } b || interval < .25 || interval > maxInterval || !double.IsFinite(interval) ||
            b.Read < a.Read || b.Written < a.Written) return (null, null);
        return ((b.Read - a.Read) / 1048576d / interval, (b.Written - a.Written) / 1048576d / interval);
    }

    internal static ProcessActivity Build(double from, Dictionary<int, AppUsage> apps, List<EngineLoad>? engines,
        bool hasDisk, double? latency)
    {
        AppUsage? competitor = null;
        if (engines != null)
        {
            var gameEngines = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in engines)
            {
                if (!apps.TryGetValue(e.Pid, out var app)) continue;
                if (app.Game) gameEngines[e.Key] = Math.Max(gameEngines.GetValueOrDefault(e.Key), e.Percent);
                if (app.Engine == null || app.Engine.Value.Percent < e.Percent)
                    apps[e.Pid] = app with { Engine = e };
            }
            // Only compare two processes on the very same adapter and node.
            foreach (var e in engines)
                if (e.Percent >= 10 && gameEngines.TryGetValue(e.Key, out var game) && game >= 10 && game + e.Percent >= 85 &&
                    apps.TryGetValue(e.Pid, out var app) && !app.Game && e.Percent > (competitor?.Engine?.Percent ?? 0))
                    competitor = app with { Engine = e };
        }
        var rows = apps.Values.Where(x => x.Game || x.Engine != null || x.Transfer > 0).ToArray();
        return new(from, engines != null, hasDisk, latency, rows, competitor);
    }

    internal bool Matches(int? gamePid)
    {
        var games = Rows.Where(x => x.Game).Take(2).ToArray();
        return games.Length == 1 && (gamePid == null || games[0].Pid == gamePid);
    }

    internal AppUsage? DiskLeader => LatencyMs >= 20 && Rows.MaxBy(x => x.Transfer) is { Transfer: >= 1 } leader ? leader : null;

    internal IEnumerable<string> Clues(int? gamePid)
    {
        if (!Matches(gamePid)) yield break;
        if (Competitor is { Engine: { } e } app)
            yield return $"{app.Name} занял {e.Percent:F0}% того же движка GPU ({e.Type}), что и игра. Сравните с повтором без этой нагрузки";
        if (DiskLeader is { } disk)
            yield return $"Задержка диска до {LatencyMs:F0} мс. В это время у {disk.Name} чтение {disk.Read:F1}, запись {disk.Write:F1} МиБ/с. Диск может быть другим. Повторите без фоновых загрузок";
    }
}

internal static class ResourceReport
{
    internal static IEnumerable<(AppUsage App, double At)> Leaders(Capture capture, bool gpu)
    {
        double Value(AppUsage x) => gpu ? x.Engine?.Percent ?? 0 : x.Transfer;
        var peaks = capture.Points.SelectMany(p => (p.Activity?.Rows ?? []).Select(x => (App: x, At: p.Seconds)))
            .Where(x => Value(x.App) > 0)
            .GroupBy(x => (x.App.Pid, x.App.Start))
            .Select(g => g.MaxBy(x => Value(x.App)))
            .OrderByDescending(x => Value(x.App)).ToArray();
        return peaks.Where(x => x.App.Game).Take(1).Concat(peaks.Where(x => !x.App.Game).Take(3));
    }

    // Only compare full sensor intervals inside this run. Multiple hitches in one interval count once.
    internal static IEnumerable<string> Recurrence(Capture capture, Benchmark run, double offset)
    {
        if (run.Spikes.Length is < 2 or >= 100) yield break;
        var samples = capture.Points.Where(p => p.Activity is { } a && a.Matches(run.ProcessId) &&
                a.From >= offset && p.Seconds <= offset + run.Seconds)
            .Select(p => (Data: p.Activity!, Hit: run.Spikes.Any(s =>
                offset + s.At > p.Activity!.From && offset + s.At <= p.Seconds))).ToArray();
        foreach (bool gpu in new[] { true, false })
        {
            var valid = samples.Where(x => gpu ? x.Data.HasGpu : x.Data.HasDisk && x.Data.LatencyMs.HasValue).ToArray();
            int hit = valid.Count(x => x.Hit), rest = valid.Length - hit;
            if (hit < 2 || rest < 5) continue;
            var top = valid.Select(x => (App: gpu ? x.Data.Competitor : x.Data.DiskLeader, x.Hit))
                .Where(x => x.App != null)
                .GroupBy(x => (x.App!.Pid, x.App.Start, Node: gpu ? x.App.Engine?.Key : null))
                .OrderByDescending(g => g.Count(x => x.Hit)).FirstOrDefault();
            if (top == null) continue;
            int matching = top.Count(x => x.Hit);
            if (matching < 2) continue;
            int ordinary = top.Count() - matching;
            string signal = gpu ? "общий движок GPU" : "лидер по объёму при задержке диска";
            string advice = matching * rest <= ordinary * hit ? "В остальных интервалах это встречалось не реже." :
                "Совпадение стоит проверить повторным прогоном.";
            yield return $"{top.First().App!.Name} · {signal} — {matching} из {hit} интервалов с пиками и {ordinary} из {rest} без пиков. {advice}";
        }
    }

    internal static void Export(Capture capture, string path)
    {
        static string Cell(string text)
        {
            if (text.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("start_s,end_s,pid,started_filetime,name,game,gpu_engine,gpu_node,gpu_pct,disk_read_mib_s,disk_write_mib_s,max_disk_avg_ms");
        foreach (var point in capture.Points)
        {
            if (point.Activity is not { } sample) continue;
            foreach (var row in sample.Rows)
                writer.WriteLine(FormattableString.Invariant($"{sample.From:F3},{point.Seconds:F3},{row.Pid},{row.Start},{Cell(row.Name)},{(row.Game ? 1 : 0)},{Cell(row.Engine?.Type ?? "")},{Cell(row.Engine?.Key ?? "")},{row.Engine?.Percent:F2},{row.Read:F4},{row.Write:F4},{sample.LatencyMs:F3}"));
        }
    }
}
