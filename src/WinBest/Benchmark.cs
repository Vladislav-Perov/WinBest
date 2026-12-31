using Microsoft.VisualBasic.FileIO;
using System.IO;
using System.Globalization;
using System.Diagnostics;

namespace WinBest;

public record Benchmark(string Game, int Count, int Skipped, double Seconds, double Average,
    double Low, double P99, int Hitches, double[] Trace, double? LowPointOne, int Slow, string StreamLabel,
    string Source, string Metric, double? GpuBusy)
{
    public FrameSpike[] Spikes { get; init; } = [];
    public double MedianMs { get; init; }
    public double? FirstCounter { get; init; }
    public int? ProcessId { get; init; }
    public DateTimeOffset Saved { get; init; }
    public double HitchesPerMinute => Hitches * 60 / Seconds;
    public double SlowPerMinute => Slow * 60 / Seconds;
    public bool Comparable(Benchmark other) =>
        Game.Equals(other.Game, StringComparison.OrdinalIgnoreCase) && Metric == other.Metric;
    public static Benchmark Read(string path)
    {
        var items = ReadStreams(path);
        if (items.Length != 1) throw new InvalidDataException("Выберите один процесс и одну цепочку кадров.");
        return items[0];
    }
    readonly record struct Key(string App, string Pid, string Chain);
    sealed class Series
    {
        public readonly List<double> Frames = [];
        public int Skipped, GpuCount;
        public double Busy;
        public double? FirstCounter;
        public readonly List<double?> Work = [];
    }
    static bool Parse(string field, out double number) =>
        double.TryParse(field.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);

    public static Benchmark[] ReadStreams(string path)
    {
        if (new FileInfo(path).Length > 256 * 1024 * 1024) throw new InvalidDataException("Предел размера CSV — 256 МиБ.");
        using var stream = File.OpenRead(path);
        return ReadStreams(stream, path, File.GetLastWriteTimeUtc(path));
    }

    internal static Benchmark[] ReadStreams(Stream input, string path, DateTimeOffset saved)
    {
        using var parser = new TextFieldParser(input) { TextFieldType = FieldType.Delimited };
        string first = parser.PeekChars(8192) ?? "";
        first = first.Split('\r','\n')[0];
        parser.SetDelimiters(first.Contains(';') ? ";" : first.Contains('\t') ? "\t" : ",");
        string[] header = parser.ReadFields() ?? [];
        int Col(string name) => Array.FindIndex(header, h => h.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
        int time = Col("MsBetweenPresents"), app = Col("Application"), pid = Col("ProcessID"), chain = Col("SwapChainAddress"), gpu = Col("MsGPUBusy");
        int qpc = Col("QPCTime");
        bool native = time < 0 && Path.GetFileName(path).Equals("frames.csv", StringComparison.OrdinalIgnoreCase);
        if (native) time = Col("Frame time (ms)");
        if (time < 0) throw new InvalidDataException("Нужен MsBetweenPresents из PresentMon или Frame time (ms) в frames.csv Cyberpunk 2077.");
        Dictionary<Key, Series> streams = [];
        int malformed = 0;
        while (!parser.EndOfData)
        {
            var fields = parser.ReadFields() ?? [];
            if (fields.Length != header.Length) { malformed++; continue; }
            string Get(int column) => column >= 0 ? fields[column].Trim() : "";
            var key = new Key(native ? "Cyberpunk2077.exe" : Get(app), Get(pid), Get(chain));
            if (!streams.TryGetValue(key, out var item))
            {
                if (streams.Count >= 4096) throw new InvalidDataException("Слишком много потоков кадров. Выберите более короткую запись.");
                streams[key] = item = new Series();
            }
            if (!Parse(Get(time), out var ms) || ms < .0001 || ms > 86400000) { item.Skipped++; continue; }
            if (gpu >= 0 && Parse(Get(gpu), out double work) && work >= 0 && work < 86400000)
            { item.GpuCount++; item.Busy += work; item.Work.Add(work); }
            else if (gpu >= 0) item.Work.Add(null);
            if (item.Frames.Count == 0 && qpc >= 0 && Parse(Get(qpc), out double ticks))
                item.FirstCounter = ticks / Stopwatch.Frequency - ms / 1000;
            item.Frames.Add(ms);
        }
        var result = new List<Benchmark>();
        foreach (var (key, item) in streams)
        {
            var frames = item.Frames;
            int n = frames.Count;
            if (n < 100) continue;
            // Chart x coordinates are elapsed time, not the ordinal number of a frame.
            double total = frames.Sum(), elapsed = 0;
            var trace = new double[Math.Min(n, 360)];
            int previous = 0;
            foreach (double frame in frames)
            {
                elapsed += frame;
                int bin = (int)Math.Round(elapsed / total * (trace.Length - 1));
                for (; previous < bin; previous++) trace[previous] = frame;
                previous = bin + 1;
                trace[bin] = Math.Max(trace[bin], frame);
            }
            var sorted = frames.ToArray();
            Array.Sort(sorted);
            double median = sorted[n / 2];
            var spikes = FrameAnalysis.Detect(frames, item.Work, median);
            frames.Clear();
            frames.AddRange(sorted);
            double LowFps(int divisor) => 1000 / frames.TakeLast((n + divisor - 1) / divisor).Average();
            string stream = native ? Path.GetFileName(Path.GetDirectoryName(path)) ?? "Cyberpunk 2077" :
                string.Join("  ·  ", new[] { key.Pid.Length > 0 ? "PID " + key.Pid : "", key.Chain }.Where(t => t.Length > 0));
            result.Add(new(key.App, n, item.Skipped + malformed, total / 1000, 1000 * n / total,
                LowFps(100), frames[(int)Math.Ceiling(n * .99) - 1], frames.Count(f => f > 50), trace,
                n >= 10000 ? LowFps(1000) : null, frames.Count(f => f > 1000d / 30), stream, path,
                native ? "Cyberpunk" : "PresentMon", item.GpuCount > 0 ? item.Busy / item.GpuCount : null)
                { Spikes = spikes, ProcessId = int.TryParse(key.Pid, out int processId) ? processId : null, MedianMs = median, FirstCounter = item.FirstCounter, Saved = saved });
        }
        if (result.Count == 0) throw new InvalidDataException("Нужно хотя бы 100 корректных кадров в одной цепочке.");
        return result.OrderByDescending(x => x.Count).ToArray();
    }
}
