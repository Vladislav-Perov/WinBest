using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;

namespace WinBest;

internal record FrameResult(Benchmark[] Runs, string? Message = null, bool Denied = false);

// Capture only a PID observed at the selected executable path. Never attach to another ETW session.
internal sealed class AutoFrames(string game, int seconds, bool elevated) : IDisposable
{
    internal const string FileName = "PresentMon-2.6.1-x64.exe";
    const string Hash = "809C339627136CB618B1C702A330045614D90BED42A9A4C74F0D817D8142845A";
    static string Binary => Path.Combine(AppContext.BaseDirectory, FileName);
    internal static bool Installed => File.Exists(Binary);
    readonly CancellationTokenSource stop = new();
    Task<FrameResult>? pending;
    volatile string status = "Ждём процесс игры";
    public string Status => status;

    public void Observe(Reading point)
    {
        if (pending != null || point.Activity == null || stop.IsCancellationRequested) return;
        var candidates = point.Activity.Rows.Where(a => a.Game).Take(2).ToArray();
        if (candidates.Length != 1)
        {
            status = candidates.Length == 0 ? "Ждём процесс игры" : "Одновременно открыты две копии игры";
            return;
        }
        var target = candidates[0];
        int remaining = (int)Math.Floor(seconds - point.Seconds);
        if (remaining < 2) return;
        status = elevated ? "Ожидаем подтверждение Windows" : "Подключаем PresentMon";
        pending = Task.Run(async () =>
        {
            try
            {
                using var process = Process.GetProcessById(target.Pid);
                if (process.StartTime.ToFileTimeUtc() != target.Start || process.HasExited)
                    return new FrameResult([], "Игра завершилась до начала записи кадров.");
                var result = await Collect(target.Pid, game, remaining, elevated, stop.Token,
                    () => status = "Кадры поступают");
                status = result.Message ?? "Запись кадров завершена";
                return result;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                status = ex is Win32Exception { NativeErrorCode: 1223 } ? "Запуск PresentMon отменён." :
                    "Не удалось записать кадры. " + ex.Message;
                return new FrameResult([], status);
            }
        });
    }

    public async Task<FrameResult> Finish()
    {
        stop.Cancel();
        if (pending == null) return new([], status + ". Для FPS запустите одну копию игры и повторите запись.");
        return await pending;
    }

    public void Dispose() { stop.Cancel(); stop.Dispose(); }

    internal static async Task<FrameResult> Collect(int pid, string game, int duration, bool elevate,
        CancellationToken stop, Action connected, string? replay = null)
    {
        if (!Installed) return new([], "В сборке нет PresentMon. Доступны встроенный тест Cyberpunk 2077 и импорт CSV.");
        using var binary = new FileStream(Binary, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (Convert.ToHexString(SHA256.HashData(binary)) != Hash)
            return new([], "Проверка PresentMon не пройдена. Восстановите файл из сборки.");
        if (stop.IsCancellationRequested) return new([]);
        if (elevate && (replay != null || duration > 60)) throw new InvalidOperationException("Допустим только минутный замер.");
        var session = "WinBest-" + Guid.NewGuid().ToString("N");
        string name = session + ".csv";
        using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 65536, 0);
        using var data = new MemoryStream();
        using var cancelRead = new CancellationTokenSource();
        var info = new ProcessStartInfo(Binary)
        {
            CreateNoWindow = !elevate, UseShellExecute = elevate, Verb = elevate ? "runas" : "",
            WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (var arg in new[] { "--process_id", pid.ToString(CultureInfo.InvariantCulture), "--session_name", session,
            "--output_file", @"\\.\pipe\" + name, "--v1_metrics", "--qpc_time", "--no_track_input", "--no_console_stats" })
            info.ArgumentList.Add(arg);
        if (replay != null)
        {
            info.ArgumentList.Add("--etl_file");
            info.ArgumentList.Add(Path.GetFullPath(replay));
        }
        else
        {
            info.ArgumentList.Add("--timed");
            info.ArgumentList.Add(duration.ToString(CultureInfo.InvariantCulture));
            info.ArgumentList.Add("--terminate_after_timed");
            info.ArgumentList.Add("--terminate_on_proc_exit");
        }

        bool overflow = false;
        async Task Drain()
        {
            await pipe.WaitForConnectionAsync(cancelRead.Token);
            connected();
            var buffer = new byte[65536];
            while (await pipe.ReadAsync(buffer, cancelRead.Token) is int n && n > 0)
            {
                if (data.Length + n > 96 * 1024 * 1024) overflow = true;
                if (!overflow) data.Write(buffer, 0, n);
            }
        }

        using var child = Process.Start(info) ?? throw new IOException("PresentMon не запустился.");
        var reader = Drain();
        var exited = child.WaitForExitAsync();
        bool truncated = false;
        try
        {
            await Task.WhenAny(exited, Task.Delay(TimeSpan.FromSeconds(duration + 6), stop));
            if (!child.HasExited && await Task.WhenAny(exited, Task.Delay(750)) != exited)
            {
                // For an elevated capture never request elevation a second time. Its own timer remains mandatory.
                if (!elevate && replay == null)
                {
                    using var end = Process.Start(new ProcessStartInfo(Binary)
                    {
                        UseShellExecute = false, CreateNoWindow = true,
                        ArgumentList = { "--session_name", session, "--terminate_existing_session" }
                    });
                }
                truncated = await Task.WhenAny(exited, Task.Delay(1500)) != exited;
            }
        }
        finally
        {
            if (!reader.IsCompleted && (truncated || !pipe.IsConnected)) cancelRead.Cancel();
            cancelRead.CancelAfter(1500);
            try { await reader; }
            catch (OperationCanceledException) when (cancelRead.IsCancellationRequested) { }
        }
        if (truncated) return new([], "Запись прервана. PresentMon завершится по таймеру или при выходе из игры.");
        if (child.ExitCode == 6) return new([], "Windows не разрешила запись кадров с текущими правами.", true);
        if (overflow) return new([], "Достигнут лимит данных кадров. Выберите более короткий замер.");
        if (data.Length == 0) return new([], child.ExitCode == 0 ? "Игра не передала кадры." :
            $"PresentMon завершился с кодом {child.ExitCode}. Датчики доступны.");
        data.Position = 0;
        try
        {
            var runs = Benchmark.ReadStreams(data, "PresentMon", DateTimeOffset.UtcNow)
                .Where(r => r.ProcessId == pid && Path.GetFileName(game).Equals(r.Game, StringComparison.OrdinalIgnoreCase)).ToArray();
            return runs.Length == 0 ? new([], "Нет кадров выбранного процесса.") : new(runs);
        }
        catch (InvalidDataException ex) { return new([], ex.Message); }
    }
}
