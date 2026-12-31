using System.IO;
using System.Windows.Controls;

namespace WinBest;

public partial class MainWindow
{
    internal readonly RunHistory history = new();
    string HistoryFile => Path.Combine(Path.GetDirectoryName(preferencesPath)!, "history.json");
    bool historyOpen, keepHistory;
    string? historyError;
    void LoadHistory()
    {
        try
        {
            history.Load(HistoryFile);
            keepHistory = File.Exists(HistoryFile);
        }
        catch (Exception ex) { historyError = ex.Message; }
    }

    void SaveHistory()
    {
        if (!keepHistory) return;
        try { Storage.Save(HistoryFile, history.Items); historyError = null; }
        catch (Exception ex) { historyError = ex.Message; }
    }

    void RememberRun(Benchmark run, Capture data)
    {
        history.Remember(run, data.Session, data.Points.All(p => p.Ac));
        SaveHistory();
    }

    void HistoryPanel()
    {
        Section($"История   ·   {history.Items.Count} из {RunHistory.Limit}", historyOpen ? "Свернуть" : "Сравнить серию", () =>
        {
            historyOpen = !historyOpen;
            Navigate(5);
        });
        if (historyError != null) Add(Note("История · " + historyError));
        if (!historyOpen)
        {
            Add(Note(keepHistory ? "История сохраняется на этом ПК." : "История доступна до выхода. Для сохранения откройте «Сравнить серию»."));
            return;
        }
        var keep = Btn(keepHistory ? "Не сохранять" : "Сохранять на ПК", () =>
        {
            if (keepHistory)
            {
                if (!Confirm("Удалить сохранённую историю с диска? В этом окне замеры останутся до выхода.", "История")) return;
                File.Delete(HistoryFile); keepHistory = false; historyError = null;
            }
            else
            {
                if (File.Exists(HistoryFile) && !Confirm("Заменить существующий файл истории?", "История")) return;
                keepHistory = true; SaveHistory();
                if (historyError != null) keepHistory = false;
            }
            Navigate(5);
        });
        var clear = Btn("Очистить", () =>
        {
            if (!Confirm("Очистить историю замеров? Исходные CSV и открытые колонки останутся.", "История")) return;
            history.Items.Clear(); SaveHistory(); Navigate(5);
        });
        var cyberpunk = Btn("Тесты Cyberpunk", async () =>
        {
            if (importing) return;
            importing = true;
            Navigate(5);
            try
            {
                var files = Cyberpunk.Runs();
                var runs = await Task.Run(() => files.Select(f =>
                {
                    try { return Benchmark.Read(f); }
                    catch (Exception) { return null; }
                }).OfType<Benchmark>().Where(x => x.Metric == "Cyberpunk" && x.Skipped == 0).ToArray());
                if (closed) return;
                foreach (var run in runs) history.Remember(run, "Встроенный тест", null);
                SaveHistory();
                importError = runs.Length == 0 ? "Нет подходящих тестов. Запустите бенчмарк в настройках графики Cyberpunk 2077." :
                    $"Прочитано тестов — {runs.Length} из {files.Length}. Повторные файлы учитываются один раз.";
            }
            catch (Exception ex) { importError = ex.Message; }
            finally { importing = false; if (!closed && page == 5) Navigate(5); }
        });
        Add(Horizontal(keep, cyberpunk, clear));
        Add(Note("Отметьте несколько замеров «До» и «После». Повторное нажатие снимает отметку. Показаны медианы и диапазоны от минимума до максимума. Для P99 и длинных кадров меньше — лучше."));
        var lines = history.Compare().ToArray();
        if (lines.Length != 0) Add(Card(Note(string.Join("\n", lines)), 12));
        foreach (var item in history.Items)
        {
            var run = item.Run;
            Button Mark(int side) => Btn(side == 0 ? "До" : "После", () =>
            {
                history.Assign(item, side);
                SaveHistory();
                Navigate(5);
            }, item.Side == side);
            string source = item.Ac == null ? "" : item.Ac.Value ? " · от сети" : " · проверьте питание";
            Add(Card(Row($"{GameName(run.Game)}   ·   {run.Saved.LocalDateTime:dd.MM HH:mm:ss}   ·   {run.Average:F1} FPS",
                $"{run.Metric}   ·   {run.Seconds:F1} с   ·   {item.Context}{source}", Horizontal(Mark(0), Mark(1))), 12));
        }
    }
}
