using System.IO;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;

namespace WinBest;

public partial class MainWindow
{
    internal readonly Benchmark?[] results = new Benchmark?[2];
    readonly Capture?[] comparisons = new Capture?[2];
    void ShowAnalysis(Benchmark run, Capture? sensors)
    {
        var diagnosis = FrameAnalysis.Explain(run, sensors);
        Add(Note(diagnosis.Summary + "\n" + diagnosis.Alignment));
        if (diagnosis.Details.Length != 0) Add(Card(FramePlot(run, diagnosis)));
    }
    bool importing;
    int targetSlot;
    Benchmark[] choices = [];
    string? importError;

    async void Import(int slot, string? file = null)
    {
        if (importing) return;
        if (file == null)
        {
            var dialog = new OpenFileDialog { Filter = "PresentMon или Cyberpunk 2077 (*.csv)|*.csv", Title = "Выберите запись" };
            if (dialog.ShowDialog(this) != true) return;
            file = dialog.FileName;
        }
        targetSlot = slot;
        importing = true; choices = []; importError = null;
        Navigate(5);
        try
        {
            var entries = await Task.Run(() => Benchmark.ReadStreams(file));
            if (entries.Length == 1) { results[slot] = entries[0]; comparisons[slot] = report; }
            else choices = entries;
        }
        catch (Exception ex) { importError = ex.Message; }
        finally { importing = false; if (!closed && page == 5) Navigate(5); }
    }

    void BenchPage()
    {
        if (importing) Add(Note("Читаем интервалы кадров…"));
        if (importError != null) Add(Note(importError));
        if (choices.Length > 0)
        {
            Section(targetSlot == 0 ? "Выберите запись «До»" : "Выберите запись «После»", "Отмена", () => { choices = []; Navigate(5); });
            foreach (var choice in choices)
                Add(Card(Row(choice.Game, $"{choice.StreamLabel}   ·   {choice.Count:N0} кадров   ·   {choice.Seconds:F1} с", Btn("Выбрать", () =>
                {
                    results[targetSlot] = choice; comparisons[targetSlot] = report; choices = []; Navigate(5);
                })), 12));
            return;
        }
        Add(Note("Загрузите два файла frames.csv из бенчмарка Cyberpunk 2077 или две записи PresentMon. Если в CSV несколько цепочек кадров, выберите одну."));
        Border Slot(int i)
        {
            var s = results[i];
            var content = new StackPanel();
            content.Children.Add(Row(i == 0 ? "До изменений" : "После изменений", s?.Game ?? "CSV не выбран", Btn(s == null ? "Открыть CSV" : "Заменить", () => Import(i), s == null)));
            if (s != null)
            {
                var origin = LabelText(s.StreamLabel.Length == 0 ? Path.GetFileName(s.Source) : s.StreamLabel, 12, "Sub", false, new Thickness(0, 6, 0, 0));
                origin.ToolTip = s.Source;
                content.Children.Add(origin);
                var graph = new Spark { Ink = BrushOf(i == 0 ? "Accent" : "Green"), Height = 68, Margin = new Thickness(0, 12, 0, 12) };
                graph.Plot(s.Trace, results.Max(x => x?.Trace.Max() ?? 0) * 1.05); content.Children.Add(graph);
                content.Children.Add(LabelText($"{s.Count:N0} кадров   ·   {s.Seconds:F1} с   ·   Пропущено {s.Skipped}", 13, "Sub"));
                void Field(string title, string value)
                {
                    var r = Row(title, "", LabelText(value, 16, "Text", true)); r.Margin = new Thickness(0, 10, 0, 0); content.Children.Add(r);
                }
                Field("Средний FPS", $"{s.Average:F1}");
                Field("1% low", $"{s.Low:F1}");
                Field("0,1% low", s.LowPointOne?.ToString("F1") ?? "—");
                Field("P99 времени кадра", $"{s.P99:F2} мс");
                Field("Дольше 33,3 мс", $"{s.SlowPerMinute:F1} / мин");
                Field("Дольше 50 мс", $"{s.HitchesPerMinute:F1} / мин");
                if (s.GpuBusy is double busy) Field("GPU Busy", $"{busy:F2} мс");
            }
            return Card(content, 16);
        }
        Add(Columns(Slot(0), Slot(1)));
        if (results[0] is { } a && results[1] is { } b)
        {
            if (!a.Comparable(b)) Add(Note("Игра или способ замера различаются. Сравните записи из одного источника."));
            else if (string.Equals(a.Source, b.Source, StringComparison.OrdinalIgnoreCase) && a.StreamLabel == b.StreamLabel)
                Add(Note("Выбрана одна и та же запись. Загрузите другой прогон."));
            else
            {
                Add(Card(Row("Изменение результата", $"Средний FPS  {b.Average / a.Average - 1:+0.0%;-0.0%;0%}     ·     1% low  {b.Low / a.Low - 1:+0.0%;-0.0%;0%}     ·     P99  {b.P99 - a.P99:+0.00;-0.00;0} мс", null, "\uE9D9")));
                if (b.Average > a.Average && (b.P99 > a.P99 || b.Low < a.Low))
                    Add(Note("Средний FPS вырос, но один из показателей плавности ухудшился. Повторите тест с тем же лимитом кадров."));
                if (Math.Abs(b.Seconds / a.Seconds - 1) > .1) Add(Note("Длительности отличаются более чем на 10%. Проверьте границы сцены."));
            }
        }
        for (int i = 1; i >= 0; i--)
            if (results[i] is { } run)
            {
                Section(i == 0 ? "Просадки до изменений" : "Просадки после изменений");
                ShowAnalysis(run, comparisons[i] ?? report);
            }
        Section("Бенчмарк Cyberpunk 2077", "Обновить  ↻", () => Navigate(5));
        try
        {
            var runs = Cyberpunk.Runs();
            if (runs.Length == 0) Add(Note("Пока нет записей в «Документы\\CD Projekt Red\\Cyberpunk 2077\\benchmarkResults». Запустите встроенный тест в настройках графики игры, затем нажмите «Обновить»."));
            foreach (var file in runs)
                Add(Card(Row(Path.GetFileName(Path.GetDirectoryName(file))!, File.GetLastWriteTime(file).ToString("dd.MM.yyyy   HH:mm:ss"),
                    Horizontal(Btn("До", () => Import(0, file)), Btn("После", () => Import(1, file)))), 12));
        }
        catch (Exception ex) { Add(Note(ex.Message)); }
        Section("Как сравнивать");
        Add(Note("Меняйте один параметр, повторяйте одинаковую сцену трижды. На графиках показаны пики времени кадра в общем масштабе. Для P99 меньше — лучше. 0,1% low доступен от 10 000 кадров."));
        Add(Note("Для PresentMon нужна колонка MsBetweenPresents, для Cyberpunk — Frame time (ms). Потоки короче 100 кадров пропускаются. CSV датчиков из «Диагностики» хранит нагрузку отдельно."));
    }
}
