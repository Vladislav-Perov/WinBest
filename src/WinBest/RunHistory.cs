using System.IO;
using System.Text.Json;

namespace WinBest;

internal record HistoryItem(Benchmark Run, string Context, bool? Ac, int Side = -1);

internal sealed class RunHistory
{
    internal const int Limit = 24;
    internal List<HistoryItem> Items { get; private set; } = [];

    static bool Valid(HistoryItem item) => item is { Side: >= -1 and <= 1, Context.Length: <= 256, Run:
        { Game.Length: > 0 and <= 260, Metric: "Cyberpunk" or "PresentMon", Count: >= 100, Seconds: > 0,
          Average: > 0, Low: > 0, P99: > 0, Hitches: >= 0, Skipped: 0, Trace.Length: > 0 and <= 360,
          Spikes.Length: <= 100, Source: "История", StreamLabel: "" } }
        && item.Run.Trace.All(x => x >= 0) && item.Run.Spikes.All(x => x is { Duration: > 0, At: >= 0 });

    internal void Load(string file)
    {
        if (!File.Exists(file)) return;
        if (new FileInfo(file).Length > 2 * 1024 * 1024) throw new InvalidDataException("Слишком большой файл истории.");
        var loaded = JsonSerializer.Deserialize<List<HistoryItem>>(File.ReadAllText(file));
        if (loaded == null || loaded.Count > Limit || loaded.Any(x => !Valid(x))) throw new InvalidDataException("Повреждён файл истории.");
        Items = loaded;
    }

    internal static bool Same(Benchmark a, Benchmark b) => a.Comparable(b) && a.Saved == b.Saved;

    internal void Remember(Benchmark run, string context, bool? ac)
    {
        if (run.Skipped != 0 || string.IsNullOrWhiteSpace(run.Game)) return;
        var clean = run with { Game = Path.GetFileName(run.Game), Source = "История", StreamLabel = "",
            ProcessId = null, FirstCounter = null };
        var entry = new HistoryItem(clean, context, ac);
        if (!Valid(entry)) return;
        int previous = Items.FindIndex(x => Same(x.Run, clean));
        if (previous >= 0)
        {
            if (Items[previous].Run.Trace.SequenceEqual(clean.Trace)) return;
            Items.RemoveAt(previous);
        }
        Items.Add(entry);
        Items = Items.OrderByDescending(x => x.Run.Saved).Take(Limit).ToList();
    }

    internal HistoryItem? Previous(Benchmark run) => Items.FirstOrDefault(x =>
        x.Run.Saved < run.Saved && run.Comparable(x.Run) && Math.Abs(run.Seconds / x.Run.Seconds - 1) <= .1);

    internal void Assign(HistoryItem item, int side)
    {
        int index = Items.IndexOf(item);
        if (index < 0 || side is < 0 or > 1) return;
        Items[index] = item with { Side = item.Side == side ? -1 : side };
    }

    internal static double Median(double[] values)
    {
        var sorted = values.Order().ToArray();
        int n = sorted.Length;
        return (sorted[n / 2] + sorted[(n - 1) / 2]) / 2;
    }

    internal IEnumerable<string> Compare()
    {
        var chosen = Items.Where(x => x.Side >= 0).ToArray();
        if (chosen.Length == 0) yield break;
        if (chosen.Any(x => !chosen[0].Run.Comparable(x.Run)))
        { yield return "В серии разные игры или источники кадров. Выберите одну игру и один способ записи."; yield break; }
        var a = chosen.Where(x => x.Side == 0).Select(x => x.Run).ToArray();
        var b = chosen.Where(x => x.Side == 1).Select(x => x.Run).ToArray();
        yield return $"До — {a.Length}   ·   После — {b.Length}   ·   Рекомендуем по три прогона одной сцены в каждом варианте.";
        if (a.Length == 0 || b.Length == 0) yield break;
        if (chosen.Select(x => x.Ac).Distinct().Count() > 1 || chosen.Any(x => x.Ac != true))
            yield return "Проверьте питание. Работа от сети не подтверждена для всей серии.";
        if (chosen.Max(x => x.Run.Seconds) > 1.1 * chosen.Min(x => x.Run.Seconds))
        { yield return "Длительности различаются более чем на 10%. Повторите запись с одинаковыми границами."; yield break; }
        string Line(string name, Func<Benchmark, double> metric)
        {
            var left = a.Select(metric).ToArray();
            var right = b.Select(metric).ToArray();
            double change = Median(right) - Median(left);
            bool noisy = Math.Abs(change) <= Math.Max(left.Max() - left.Min(), right.Max() - right.Min());
            string note = noisy && Math.Min(a.Length,b.Length) >= 3 ? "   ·   в пределах разброса" : "";
            return $"{name}    {Median(left):F1} [{left.Min():F1}–{left.Max():F1}]   →   {Median(right):F1} [{right.Min():F1}–{right.Max():F1}]   ·   Δ {change:+0.0;-0.0;0}{note}";
        }
        yield return Line("FPS", x => x.Average);
        yield return Line("1% low", x => x.Low);
        yield return Line("P99, мс", x => x.P99);
        yield return Line("Кадры > 50 мс / мин", x => x.HitchesPerMinute);
    }
}
