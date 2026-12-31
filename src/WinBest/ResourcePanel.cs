using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace WinBest;

public partial class MainWindow
{
    bool choosingGame, readingFrames;
    Benchmark[] frameOptions = [];

    void RecordingControls(string name)
    {
        var choose = Btn(choosingGame ? "Свернуть" : "Выбрать игру", () => { choosingGame = !choosingGame; Navigate(7); });
        var available = prefs.Games.ToList();
        if (detectedCyberpunk != null && !available.Contains(detectedCyberpunk, StringComparer.OrdinalIgnoreCase))
            available.Add(detectedCyberpunk);
        if (available.Count == 0)
        {
            choose.Content = "Добавить игру";
            choose.Click += (_, _) => { choosingGame = false; ShowGame(null); };
        }
        Button Duration(int value, string label)
        {
            var button = Btn(label, () => { seconds = value; Navigate(7); });
            button.Padding = new Thickness(10, 8, 10, 8);
            if (value == seconds) { button.Background = BrushOf("Tint"); button.BorderBrush = BrushOf("Accent"); }
            return button;
        }
        var start = Btn("Начать запись", () => { choosingGame = false; _ = Record(seconds); }, true);
        start.IsEnabled = !readingFrames;
        var actions = Horizontal(choose, Duration(60, "1 мин"), Duration(120, "2 мин"), Duration(600, "10 мин"), start);
        Add(Card(Row(name, diagnosticGame == null ? "Без привязки к игре" : prefs.For(diagnosticGame).Goal, actions), 13));
        if (traceDenied && diagnosticGame != null && !readingFrames)
            Add(Card(Row("Кадры с подтверждением Windows", "Только для этой записи. Запрос появится, когда WinBest увидит игру. Даже при ранней остановке PresentMon может работать до конца минуты.",
                Btn("Записать 1 мин", () => { choosingGame = false; _ = Record(60, elevate: true); })), 12));
        if (!choosingGame) return;
        var list = new WrapPanel();
        foreach (var path in available.OrderBy(GameName, StringComparer.CurrentCultureIgnoreCase).Prepend(null))
        {
            var button = Btn(path == null ? "Вся система" : GameName(path), () =>
            {
                diagnosticSelectionMade = true;
                diagnosticGame = path;
                choosingGame = false;
                Navigate(7);
            }, path == diagnosticGame);
            button.ToolTip = path;
            button.Margin = new Thickness(0, 0, 7, 7);
            list.Children.Add(button);
        }
        Add(Card(list, 12));
    }

    async void AttachFrames(Capture data)
    {
        if (readingFrames || captureCancellation != null) return;
        var dialog = new OpenFileDialog { Filter = "PresentMon или Cyberpunk 2077 (*.csv)|*.csv", Title = "Кадры того же прогона" };
        if (dialog.ShowDialog(this) != true) return;
        string file = dialog.FileName;
        readingFrames = true;
        linkError = null;
        frameOptions = [];
        Navigate(7);
        try
        {
            var found = await Task.Run(() => Benchmark.ReadStreams(file)
                .Where(run => FrameAnalysis.Offset(run, data, out _) != null).ToArray());
            if (closed || report != data) return;
            if (found.Length == 1) { linkedRun = found[0]; RememberRun(linkedRun, data); }
            else if (found.Length == 0) linkError = "Нет совпадения игры и времени записи. Нужен CSV этого замера без пропусков, для PresentMon — с QPCTime.";
            else frameOptions = found;
        }
        catch (Exception ex) { if (report == data) linkError = ex.Message; }
        finally { readingFrames = false; if (!closed && page == 7) Navigate(7); }
    }

    void FramePanel(Capture data)
    {
        if (readingFrames) { Add(Note("Сопоставляем CSV с записью…")); return; }
        if (frameOptions.Length > 0)
        {
            Section("Выберите поток кадров", "Отмена", () => { frameOptions = []; Navigate(7); });
            foreach (var option in frameOptions)
                Add(Card(Row(option.Game, $"{option.StreamLabel}   ·   {option.Count:N0} кадров", Btn("Выбрать", () =>
                {
                    linkedRun = option; RememberRun(option, data); frameOptions = []; Navigate(7);
                })), 12));
            return;
        }
        if (linkError != null) Add(Note(linkError + (linkedRun == null ? "" : " Показан предыдущий CSV.")));
        if (linkedRun is { } run)
        {
            Section($"{data.Label}   ·   {run.Average:F1} FPS   ·   {run.Metric}", "Другой CSV", () => AttachFrames(data));
            ShowAnalysis(run, data);
            void UseRun(int slot)
            {
                results[slot] = run;
                comparisons[slot] = data;
                choices = []; importError = null;
                Navigate(5);
            }
            var actions = Horizontal(Btn("В колонку «До»", () => UseRun(0)), Btn("В колонку «После»", () => UseRun(1)));
            if (history.Previous(run) is { } older)
            {
                actions.Children.Add(Btn("С предыдущим", () =>
                {
                    results[0] = older.Run; comparisons[0] = null; UseRun(1);
                }, true));
                double delta = run.Low - older.Run.Low;
                Add(Note($"Предыдущий замер {older.Run.Saved.LocalDateTime:dd.MM HH:mm}   ·   Δ 1% low {delta:+0.0;-0.0;0} FPS   ·   Δ P99 {run.P99 - older.Run.P99:+0.00;-0.00;0} мс. Сверьте сцену и питание."));
            }
            Add(actions);
        }
        else if (data.GameExe == null)
            Add(Note("Записана вся система. Для разбора просадок выберите игру до следующей записи и сохраните CSV кадров того же прогона."));
        else Add(Card(Row("Есть нагрузка, нужны кадры", "Добавьте CSV того же прогона из PresentMon с QPCTime или frames.csv из теста Cyberpunk 2077.",
            Btn("Связать с CSV", () => AttachFrames(data))), 13));
    }

    void ResourcePanel(Capture data)
    {
        var samples = data.Points.Select(p => p.Activity).OfType<ProcessActivity>().ToArray();
        bool gpuAvailable = samples.Any(x => x.HasGpu), diskAvailable = samples.Any(x => x.HasDisk);
        if (data.GameExe != null && samples.Length > 0 && !samples.Any(x => x.Rows.Any(r => r.Game)))
            Add(Note("Во время замера не удалось увидеть процесс выбранной игры. Проверьте путь к EXE и повторите запись в игровой сцене."));
        void Export()
        {
            var dialog = new SaveFileDialog { Filter = "Нагрузка процессов (*.csv)|*.csv",
                Title = "В файле будут имена процессов и PID", FileName = $"WinBest-processes-{data.Start:yyyyMMdd-HHmmss}.csv" };
            if (dialog.ShowDialog(this) == true) ResourceReport.Export(data, dialog.FileName);
        }
        Section("Пики по процессам", samples.Any(x => x.Rows.Length != 0) ? "CSV процессов" : null, Export);
        Border List(bool gpu)
        {
            var content = new StackPanel();
            content.Children.Add(LabelText(gpu ? "GPU   ·   самый занятый движок" : "Диск   ·   чтение и запись", 15, "Accent", true));
            var leaders = ResourceReport.Leaders(data, gpu).ToArray();
            if (leaders.Length == 0)
                content.Children.Add(Note((gpu ? gpuAvailable : diskAvailable) ? "Активность не обнаружена." : "Нет доступных счётчиков."));
            foreach (var (app, at) in leaders)
            {
                string detail = gpu ? $"{app.Engine!.Value.Type}   ·   {app.Engine.Value.Percent:F1}%" :
                    $"Чтение {app.Read:F2}   ·   Запись {app.Write:F2} МиБ/с";
                var row = Row(app.Label, $"{at:F1} с   ·   {detail}");
                row.Margin = new Thickness(0, 9, 0, 0);
                content.Children.Add(row);
            }
            return Card(content, 14);
        }
        Add(Columns(List(true), List(false)));
        var delay = samples.Max(x => x.LatencyMs);
        Add(Note((delay.HasValue ? $"Наибольшая средняя задержка диска за интервал — {delay:F1} мс. " : "Задержка дисков недоступна. ") +
            "Время указано от начала записи датчиков. Пики могли возникнуть в разные моменты."));
    }
}
