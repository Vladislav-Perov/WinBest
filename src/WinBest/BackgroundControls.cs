using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;

namespace WinBest;

public partial class MainWindow
{
    readonly DispatcherTimer backgroundTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    List<WindowLoad> previousLoad = [];
    long measuredAt;
    bool samplingWindows;
    string? backgroundProblem;
    readonly HashSet<BackgroundWindow> adjusted = [];
    int backgroundGeneration;

    string[] Candidates(string? game) => prefs.For(game).BackgroundApps
        .Where(p => BackgroundPolicy.Allowed(p, prefs.Games)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    void WatchBackground()
    {
        backgroundGeneration++;
        previousLoad.Clear();
        adjusted.Clear();
        backgroundTimer.Stop();
        backgroundProblem = null;
        if (active && Candidates(playing).Length > 0)
        {
            backgroundTimer.Start();
            SampleWindows();
        }
    }

    async void SampleWindows()
    {
        if (locked || samplingWindows || closed || !active) return;
        int version = backgroundGeneration;
        var paths = Candidates(playing);
        samplingWindows = true;
        try
        {
            var next = await Task.Run(() => BackgroundPolicy.Scan(paths));
            if (version != backgroundGeneration || closed || !active || locked) return;
            long time = Stopwatch.GetTimestamp();
            var foreground = BackgroundPolicy.ForegroundPid();
            int count = adjusted.Count;
            if (adjusted.Any(w => w.Pid == foreground))
            {
                profile.ReleaseForeground(foreground);
                adjusted.RemoveWhere(w => w.Pid == foreground);
            }
            foreach (var target in BackgroundPolicy.Busy(previousLoad, next, Stopwatch.GetElapsedTime(measuredAt, time).TotalSeconds, Environment.ProcessorCount))
                if (target.Pid != foreground && !adjusted.Contains(target))
                {
                    profile.Lower(target);
                    adjusted.Add(target);
                }
            previousLoad = next.Where(x => x.Target.Pid != foreground).ToList();
            measuredAt = time;
            if (adjusted.Count != count && (page == 1 || page == 2 && editingGame == playing)) Navigate(page);
        }
        catch (Exception ex)
        {
            if (version != backgroundGeneration || closed) return;
            backgroundProblem = ex.Message;
            backgroundTimer.Stop();
            if (page is 1 or 2) Navigate(page);
        }
        finally { samplingWindows = false; }
    }

    void BackgroundPanel(string? game, GameProfile item, Action commit)
    {
        Section(item.Overrides?.Contains(nameof(item.BackgroundApps)) == true ? "Фоновые приложения   ·   Свой список" : "Фоновые приложения", Editable ? "+   Выбрать .exe" : null, () =>
        {
            var dialog = new OpenFileDialog { Filter = "Приложение (*.exe)|*.exe", Title = "Что можно временно замедлить?" };
            if (dialog.ShowDialog(this) != true || !Editable) return;
            if (!BackgroundPolicy.Allowed(dialog.FileName, prefs.Games))
                throw new InvalidOperationException("Системные компоненты, известные службы, игровые клиенты и добавленные игры исключены.");
            if (!item.BackgroundApps.Contains(dialog.FileName, StringComparer.OrdinalIgnoreCase))
            {
                item.BackgroundApps.Add(dialog.FileName);
                commit();
            }
        });
        Add(Note("При нагрузке от 2% ЦП за 6 с выбранным фоновым окнам можно снизить обычный приоритет на одну ступень. При переходе в окно или после игры WinBest вернёт его. Не добавляйте драйверы, защиту и голосовую связь."));
        if (backgroundProblem != null && playing == game) Add(Note("Управление фоном остановлено. " + backgroundProblem));
        foreach (var path in item.BackgroundApps)
        {
            var remove = Btn("Исключить", () => { item.BackgroundApps.Remove(path); commit(); });
            remove.IsEnabled = Editable;
            bool tracked = playing == game && adjusted.Any(t => string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase));
            Add(Card(Row(Path.GetFileName(path) + (tracked ? "   ·   В снимке для отката" : ""), path, remove), 12));
        }
    }
}
