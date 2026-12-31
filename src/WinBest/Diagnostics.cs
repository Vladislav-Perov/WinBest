using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WinBest;

public record GpuData(uint? Load, double? Used, double? Total, uint? Temperature, uint? Clock);

internal sealed class NvidiaMonitor : IDisposable
{
    // Only the NVIDIA driver installed in System32. No background helper or driver install.
    const string Lib = "nvml.dll";
    [StructLayout(LayoutKind.Sequential)] struct Memory { public ulong Total, Free, Used; }
    [StructLayout(LayoutKind.Sequential)] struct Load { public uint Gpu, Memory; }
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlInit_v2();
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlShutdown();
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out nint handle);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetName(nint handle, [Out] byte[] name, uint size);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetTemperature(nint handle, uint sensor, out uint value);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetClockInfo(nint handle, uint type, out uint value);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetMemoryInfo(nint handle, out Memory value);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetUtilizationRates(nint handle, out Load value);
    nint handle;
    bool started;
    public string Name { get; } = "Датчики NVIDIA недоступны";
    public NvidiaMonitor()
    {
        try
        {
            started = nvmlInit_v2() == 0;
            if (!started || nvmlDeviceGetHandleByIndex_v2(0, out var gpu) != 0) return;
            handle = gpu;
            byte[] name = new byte[128];
            Name = nvmlDeviceGetName(gpu, name, (uint)name.Length) == 0 ? Encoding.UTF8.GetString(name).TrimEnd('\0') : "NVIDIA GPU 0";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
    }
    public GpuData? Read()
    {
        if (handle == 0) return null;
        try
        {
            bool memory = nvmlDeviceGetMemoryInfo(handle, out var v) == 0 && v.Total > 0 && v.Used <= v.Total;
            return new(nvmlDeviceGetUtilizationRates(handle, out var u) == 0 ? u.Gpu : null,
                memory ? v.Used / 1048576d : null, memory ? v.Total / 1048576d : null,
                nvmlDeviceGetTemperature(handle, 0, out var t) == 0 ? t : null,
                nvmlDeviceGetClockInfo(handle, 0, out var c) == 0 ? c : null);
        }
        catch (EntryPointNotFoundException) { return null; }
    }
    public void Dispose()
    {
        if (started) { nvmlShutdown(); started = false; }
        handle = 0;
    }
}

public record Reading(double Seconds, Sample System, GpuData? Gpu, bool Ac, CpuGroup? Leader = null)
{
    internal Dictionary<string,double> Cores { get; init; } = [];
    internal ProcessActivity? Activity { get; init; }
}
public record CpuGroup(string Name, double Percent);
public record Capture(string Label, bool Smooth, string Adapter, DateTimeOffset Start, Reading[] Points, CpuGroup[] OtherProcesses)
{
    internal string Session { get; init; } = "Ручной замер";
    public string? GameExe { get; init; }
    public double CounterStart { get; init; }
    public static CpuGroup[] Leaders(IEnumerable<TaskRow> tasks, string? gameExe) =>
        tasks.Where(t => t.Cpu != null && t.Pid != Environment.ProcessId &&
            !string.Equals(t.Name, Path.GetFileNameWithoutExtension(gameExe), StringComparison.OrdinalIgnoreCase))
        .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
        .Select(group => new CpuGroup(group.Key, group.Sum(t => t.Cpu!.Value)))
        .Where(x => x.Percent >= .5).OrderByDescending(x => x.Percent).Take(5).ToArray();

    public static async Task<Capture> Run(string label, bool smooth, int duration, IProgress<Reading>? progress, CancellationToken token,
        string? gameExe = null, bool finishOnBenchmark = false, Action<Reading>? observe = null)
    {
        using var gpu = new NvidiaMonitor();
        var finish = PcMonitor.StartCpuSample();
        var monitor = new PcMonitor();
        monitor.Read();
        List<Reading> points = [];
        using var tracker = new ProcessTracker(gameExe);
        var start = DateTimeOffset.Now;
        var counter = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        var clock = Stopwatch.StartNew();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                var elapsed = clock.Elapsed.TotalSeconds;
                var point = new Reading(elapsed, monitor.Read(), gpu.Read(), PcMonitor.OnAC, tracker.Sample(elapsed)) { Activity = tracker.Activity, Cores = tracker.Cores };
                points.Add(point);
                observe?.Invoke(point);
                progress?.Report(point);
                if (finishOnBenchmark && Cyberpunk.IsGame(gameExe) && points.Count % 4 == 0)
                {
                    try
                    {
                        // Wait for the game to finish flushing the file before reading.
                        var newest = Cyberpunk.Runs().FirstOrDefault();
                        if (newest != null && File.GetLastWriteTimeUtc(newest) is var written &&
                            written >= start.UtcDateTime && written <= DateTime.UtcNow.AddSeconds(-3)) break;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { finishOnBenchmark = false; }
                }
                if (point.Seconds >= duration - .05 || points.Count >= duration) break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        return new(label, smooth, gpu.Name, start, points.ToArray(), Leaders(finish(), gameExe))
            { GameExe = gameExe, CounterStart = counter };
    }

    public IEnumerable<string> Advice()
    {
        if (Points.Length < 10) { yield return "Для выводов нужно минимум 10 секунд записи в игровой сцене."; yield break; }
        if (Points.Any(p => !p.Ac)) yield return "Проверьте питание. Часть замера прошла без подтверждённого подключения к сети.";
        if (Points.Count(p => p.System.Ram >= 90) >= Points.Length * .2)
            yield return "ОЗУ занято на 90% и более в заметной части записи. Проверьте тяжёлые приложения перед повтором.";
        if (Points.Count(p => p.System.Cpu >= 85) >= Points.Length * .2)
            yield return "Высокая нагрузка на ЦП. Проверьте список процессов за 10 секунд и повторите тест без лишних фоновых задач.";
        if (Points.Count(p => p.Gpu?.Load >= 95) >= Points.Length * .5)
            yield return "GPU был занят минимум на 95% половину записи или дольше. Сравните с меньшим масштабом рендера в той же сцене.";
        if (Points.Count(p => p.Gpu is { Used: double used, Total: > 0 } g && used >= .9 * g.Total) >= Points.Length * .2)
            yield return "Занято более 90% VRAM. Сравните пики времени кадра с меньшей нагрузкой на видеопамять. Это общий расход видеокарты.";
        if (Points.All(p => p.Gpu?.Load == null)) yield return "Данных о загрузке NVIDIA нет. Проверьте выбор GPU в параметрах Windows.";
        else if (Points.All(p => p.Gpu?.Load < 10)) yield return "Нагрузка NVIDIA низкая. Если шёл игровой тест, проверьте используемый адаптер и ограничитель кадров.";
        var busy = Points.Where(p => p.Gpu is { Load: >= 90, Clock: > 0 }).ToList();
        if (busy.Count >= 30 && busy.TakeLast(10).Average(p => (double)p.Gpu!.Clock!.Value) < busy.Take(10).Average(p => (double)p.Gpu!.Clock!.Value) * .9)
            yield return "Частота GPU под нагрузкой снизилась более чем на 10%. Сравните одинаковые сцены после прогрева и проверьте охлаждение и питание.";
        yield return Smooth ? "Цель — плавность. Сравните P99 и число кадров дольше 50 мс в минуту при одном лимите FPS." :
            "Цель — максимум FPS. Сравните средний FPS и проверьте, не упал ли 1% low.";
    }
    public void Export(string path)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        var cores = Points.SelectMany(p => p.Cores.Keys).Distinct().Order().ToArray();
        writer.WriteLine("timestamp,elapsed_s,cpu_pct,ram_pct,ram_used_gib,ac_confirmed,gpu_pct,vram_mib,vram_total_mib,gpu_temp_c,gpu_mhz" + string.Concat(cores.Select(id => ",cpu_" + id.Replace('/', '_') + "_pct")));
        foreach (var p in Points)
        {
            writer.Write(FormattableString.Invariant($"{Start.AddSeconds(p.Seconds):O},{p.Seconds:F3},{p.System.Cpu:F2},{p.System.Ram:F2},{p.System.Used:F3},{p.Ac},{p.Gpu?.Load},{p.Gpu?.Used:F1},{p.Gpu?.Total:F1},{p.Gpu?.Temperature},{p.Gpu?.Clock}"));
            foreach (var id in cores) writer.Write(p.Cores.TryGetValue(id, out var value) ? FormattableString.Invariant($",{value:F2}") : ",");
            writer.WriteLine();
        }
    }
}
