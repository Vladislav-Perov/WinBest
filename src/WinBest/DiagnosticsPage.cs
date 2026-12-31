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
    bool traceDenied;
    AutoFrames? autoFrames;
    Reading? latest;
    TextBlock? live;
    void DisplayLive()
    {
        if (page != 7 || live == null || latest is not { } p) return;
        live.Text = $"{p.Seconds:F0} / {recordingDuration} с   ·   ЦП {p.System.Cpu:F0}%   ·   ОЗУ {p.System.Ram:F0}%   ·   GPU {p.Gpu?.Load?.ToString() ?? "—"}%   ·   VRAM {p.Gpu?.Used?.ToString("F0") ?? "—"} МиБ   ·   {p.Gpu?.Temperature?.ToString() ?? "—"} °C";
        if (autoFrames != null) live.Text += "\n" + autoFrames.Status;
    }
    internal async Task Record(int duration, bool fromProfile = false, bool elevate = false)
    {
        if (captureCancellation != null) return;
        using var cts = new CancellationTokenSource();
        captureCancellation = cts;
        recordingDuration = duration;
        recordingWithProfile = fromProfile;
        string session = active ? "Профиль при старте" : "Без профиля при старте";
        var path = diagnosticGame;
        var label = path == null ? "Вся система" : GameName(path);
        bool smooth = prefs.For(path).Smooth;
        using var frames = path == null ? null : new AutoFrames(path, duration, elevate);
        autoFrames = frames;
        latest = null;
        var progress = new Progress<Reading>(point =>
        {
            if (captureCancellation != cts || closed) return;
            latest = point; DisplayLive();
        });
        if (!fromProfile) Navigate(7);
        try
        {
            var capture = await Task.Run(() => Capture.Run(label, smooth, duration, progress, cts.Token, path, fromProfile, point => frames?.Observe(point)));
            var collected = frames == null ? null : await frames.Finish();
            if (capture.Points.Length > 0)
            {
                report = capture = capture with { Session = session };
                linkedRun = null; linkError = null; frameOptions = [];
                try { linkedRun = await Task.Run(() => FrameAnalysis.FindRun(capture)); }
                catch (Exception ex) { linkError = ex.Message; }
                traceDenied = collected?.Denied == true;
                if (linkedRun == null && collected != null)
                {
                    var matched = collected.Runs.Where(r => FrameAnalysis.Offset(r, capture, out _) != null).ToArray();
                    if (matched.Length == 1) linkedRun = matched[0];
                    else if (matched.Length > 1) frameOptions = matched;
                    else linkError ??= collected.Message ?? "Не удалось связать время кадров с датчиками.";
                }
                if (!closed && linkedRun != null) RememberRun(linkedRun, capture);
            }
        }
        catch (Exception ex) { if (!closed) Error(ex); }
        finally
        {
            autoFrames = null;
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
            detectedCyberpunk ??= Cyberpunk.Detect();
            if (!diagnosticSelectionMade) diagnosticGame = playing ?? HomeGame ?? detectedCyberpunk;
            if (diagnosticGame != null && !prefs.Games.Contains(diagnosticGame) && diagnosticGame != detectedCyberpunk) diagnosticGame = null;
        }
        var game = diagnosticGame;
        var running = captureCancellation != null;
        if (report == null && !running)
            Add(Note("Запустите игру и начните запись перед нужной сценой. WinBest попробует получить кадры через PresentMon. Для Cyberpunk 2077 можно запустить встроенный тест."));
        var name = game == null ? "Вся система" : GameName(game);
        if (!running && report == null && (active || prefs.Auto))
            Add(Note(active ? "Профиль уже действует. Для исходного замера завершите его." : "Автоматика включена. Для исходного замера без профиля отключите её на главной."));
        if (!running) RecordingControls(name);
        else
        {
            Add(Card(Row(name, "Запись идёт. Можно свернуть окно.", Btn("Завершить", () => captureCancellation?.Cancel(), true), "\uE950")));
            live = LabelText("Подключаем датчики…", 14, "Accent", true, new Thickness(0, 6, 0, 12));
            Add(live); DisplayLive();
        }
        if (report is { } data && !running)
        {
            Section($"Последний замер   ·   {data.Label}", "CSV датчиков", () =>
            {
                var dlg = new SaveFileDialog { Filter = "Датчики (*.csv)|*.csv", FileName = $"WinBest-{data.Start:yyyyMMdd-HHmmss}.csv" };
                if (dlg.ShowDialog(this) == true) data.Export(dlg.FileName);
            });
            var points = data.Points;
            Add(Note($"{data.Start:HH:mm:ss}   ·   {points[^1].Seconds:F0} с   ·   {data.Adapter}   ·   {points[^1].System.Power}"));
            FramePanel(data);
            ResourcePanel(data);
            Section("Система и видеокарта");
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
            var processors = points.SelectMany(p => p.Cores).GroupBy(pair => pair.Key)
                .Select(g => new { Name = g.Key, Hot = g.Count(p => p.Value >= 95), Samples = g.Count(), Peak = g.Max(p => p.Value) })
                .OrderByDescending(x => x.Hot).ThenByDescending(x => x.Peak).ToArray();
            if (processors.Length > 0)
            {
                var top = processors[0];
                Add(Note($"Логических ЦП — {processors.Length}. ЦП {top.Name} достигал {top.Peak:F0}%. Загрузка от 95% в {top.Hot} из {top.Samples} интервалов. Все значения есть в CSV датчиков."));
            }
            Section("Что проверить", "Сравнить FPS  →", () => Navigate(5));
            if (BackgroundPicker.Suggest(data, prefs.Games) is { } hint)
                Add(Card(Row("Фон при высокой загрузке ЦП", hint, Btn("Настроить фон", OpenBackgroundRules))));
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
            Add(Note("Новая запись заменит предыдущую. Если нужны данные, сохраните CSV датчиков и процессов до следующего прогона. Запись сама по себе не включает профиль."));
        }
    }
    bool diagnosticSelectionMade;
}
