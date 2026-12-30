using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;

namespace WinBest;

public partial class MainWindow
{
    string? diagnosticGame;
    int seconds = 120;
    int recordingDuration;
    bool recordingWithProfile;
    CancellationTokenSource? captureCancellation;
    internal Capture? report;
    internal Benchmark? linkedRun;
    string? linkError;
    Reading? latest;
    TextBlock? live;
    void DisplayLive()
    {
        if (page != 7 || live == null || latest is not { } p) return;
        live.Text = $"{p.Seconds:F0} / {recordingDuration} с   ·   ЦП {p.System.Cpu:F0}%   ·   ОЗУ {p.System.Ram:F0}%   ·   GPU {p.Gpu?.Load?.ToString() ?? "—"}%   ·   VRAM {p.Gpu?.Used?.ToString("F0") ?? "—"} МиБ   ·   {p.Gpu?.Temperature?.ToString() ?? "—"} °C";
    }
    internal async Task Record(int duration, bool fromProfile = false)
    {
        if (captureCancellation != null) return;
        using var cts = new CancellationTokenSource();
        captureCancellation = cts;
        recordingDuration = duration;
        recordingWithProfile = fromProfile;
        var path = diagnosticGame;
        var label = path == null ? "Вся система" : GameName(path);
        bool smooth = prefs.For(path).Smooth;
        latest = null;
        var progress = new Progress<Reading>(point =>
        {
            if (captureCancellation != cts || closed) return;
            latest = point; DisplayLive();
        });
        if (!fromProfile) Navigate(7);
        try
        {
            var capture = await Task.Run(() => Capture.Run(label, smooth, duration, progress, cts.Token, path, fromProfile));
            if (capture.Points.Length > 0)
            {
                report = capture;
                linkedRun = null; linkError = null;
                try { linkedRun = await Task.Run(() => FrameAnalysis.FindRun(capture)); }
                catch (Exception ex) { linkError = ex.Message; }
            }
        }
        catch (Exception ex) { if (!closed) Error(ex); }
        finally
        {
            captureCancellation = null;
            recordingWithProfile = false;
            if (!closed && page is 0 or 7 or 8) Navigate(page);
            else if (!closed) SessionControls();
        }
    }
    void DiagnosticsPage()
    {
        if (captureCancellation == null)
        {
            if (!diagnosticSelectionMade) diagnosticGame ??= playing ?? prefs.Games.FirstOrDefault(Cyberpunk.IsGame);
            if (diagnosticGame != null && !prefs.Games.Contains(diagnosticGame)) diagnosticGame = null;
        }
        var game = diagnosticGame;
        var running = captureCancellation != null;
        Add(Note("Датчики всего ПК и первой NVIDIA опрашиваются раз в секунду. При выборе Cyberpunk WinBest найдёт один новый frames.csv за время записи и разберёт просадки."));
        var name = game == null ? "Вся система" : GameName(game);
        if (!running)
        {
            var choose = Btn("Сменить", () =>
            {
                int i = diagnosticGame == null ? -1 : prefs.Games.IndexOf(diagnosticGame);
                diagnosticGame = i + 1 < prefs.Games.Count ? prefs.Games[i + 1] : null;
                diagnosticSelectionMade = true;
                Navigate(7);
            });
            choose.IsEnabled = prefs.Games.Count > 0;
            var duration = Btn($"{seconds} с", () => { seconds = seconds switch { 60 => 120, 120 => 600, _ => 60 }; Navigate(7); });
            var start = Btn("Начать запись", () => _ = Record(seconds), true);
            Add(Card(Row(name, game == null ? "Общая диагностика" : prefs.For(game).Goal, Horizontal(choose, duration, start), "\uE950")));
        }
        else
        {
            Add(Card(Row(name, "Запись идёт. Можно свернуть окно.", Btn("Завершить", () => captureCancellation?.Cancel(), true), "\uE950")));
            live = LabelText("Подключаем датчики…", 14, "Accent", true, new Thickness(0, 6, 0, 12));
            Add(live); DisplayLive();
        }
        if (report is { } data && !running)
        {
            Section($"Последний замер   ·   {data.Label}", "Сохранить CSV", () =>
            {
                var dlg = new SaveFileDialog { Filter = "Датчики (*.csv)|*.csv", FileName = $"WinBest-{data.Start:yyyyMMdd-HHmmss}.csv" };
                if (dlg.ShowDialog(this) == true) data.Export(dlg.FileName);
            });
            var points = data.Points;
            Add(Note($"{data.Start:HH:mm:ss}   ·   {points[^1].Seconds:F0} с   ·   {data.Adapter}   ·   {points[^1].System.Power}"));
            Border Metric(string label, string unit, Func<Reading,double?> value, double? scale = null)
            {
                var series = points.Select(value).OfType<double>().ToArray();
                var stack = new StackPanel();
                stack.Children.Add(LabelText(label, 14, "Sub", true));
                if (series.Length != 0)
                {
                    var spark = new Spark { Height = 50, Ink = BrushOf("Accent"), Margin = new Thickness(0, 6, 0, 6) };
                    spark.Plot(series, scale ?? Math.Max(1, series.Max() * 1.08));
                    stack.Children.Add(spark);
                    stack.Children.Add(LabelText($"Сред. {series.Average():F0}  ·  Пик {series.Max():F0} {unit}", 13));
                }
                else stack.Children.Add(LabelText("Нет данных", 13));
                return Card(stack, 12);
            }
            Add(Columns(Metric("ЦП", "%", p => p.System.Cpu, 100), Metric("ОЗУ", "%", p => p.System.Ram, 100),
                Metric("GPU", "%", p => p.Gpu?.Load, 100)));
            Add(Columns(Metric("Видеопамять", "МиБ", p => p.Gpu?.Used, points.Max(p => p.Gpu?.Total)),
                Metric("Температура GPU", "°C", p => p.Gpu?.Temperature, 100), Metric("Частота GPU", "МГц", p => p.Gpu?.Clock)));
            if (linkedRun is { } run)
            {
                Section($"Cyberpunk 2077   ·   {run.Average:F1} FPS");
                ShowAnalysis(run, data);
                void UseRun(int slot)
                {
                    results[slot] = run;
                    comparisons[slot] = data;
                    choices = []; importError = null;
                    Navigate(5);
                }
                Add(Horizontal(Btn("В колонку «До»", () => UseRun(0)), Btn("В колонку «После»", () => UseRun(1))));
            }
            else if (Cyberpunk.IsGame(data.GameExe))
                Add(Note(linkError ?? "За время замера нет однозначной записи бенчмарка. Выберите файл в «Сравнение FPS»."));
            Section("Что проверить", "Сравнить FPS  →", () => Navigate(5));
            foreach (var line in data.Advice()) Add(Note("•   " + line));
            Section("Другие процессы за время замера", "Все процессы  →", () => Navigate(3));
            if (data.OtherProcesses.Length == 0) Add(Note("Среди доступных процессов нет групп со средней загрузкой от 0,5% ЦП."));
            else
            {
                var leaders = new StackPanel();
                foreach (var group in data.OtherProcesses)
                {
                    var row = Row(group.Name, "", LabelText($"{group.Percent:F1}% ЦП", 14, "Accent", true));
                    row.Margin = new Thickness(0, 4, 0, 4); leaders.Children.Add(row);
                }
                Add(Card(leaders));
                Add(Note("Средняя загрузка по имени процесса. Учтены процессы, доступные в начале и конце записи, кроме WinBest и выбранной игры. Не закрывайте системные процессы."));
            }
        }
        if (!running)
        {
            if (Cyberpunk.IsGame(game)) Add(Card(Row("Cyberpunk 2077", "Прогрейте игру. Перед встроенным тестом запустите запись на 120 секунд, затем вернитесь к игре. После прогона откройте сравнение FPS.", Btn("К результатам", () => Navigate(5)))));
            Add(Note("Нажмите на длительность, чтобы выбрать 60, 120 или 600 секунд. Новая запись заменяет прошлую в памяти. Сохраните CSV до следующего прогона или выхода. Замер не включает профиль автоматически."));
        }
    }
    bool diagnosticSelectionMade;
}
