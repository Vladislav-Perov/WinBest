using Microsoft.Win32;
using System.Windows.Controls;
using System.IO;
using System.Windows.Threading;

namespace WinBest;

public partial class MainWindow
{
    readonly DispatcherTimer backgroundTimer = new() { Interval = TimeSpan.FromSeconds(BackgroundSession.Interval) };
    readonly DispatcherTimer focusTimer = new() { Interval = TimeSpan.FromMilliseconds(750) };
    BackgroundSession? background;
    PcMonitor? backgroundCpu;
    string[] observed = [];
    string? backgroundProblem, lastBackground;
    bool samplingWindows;
    Action? refreshBackground;
    CancellationTokenSource? pickerCancellation;
    DockPanel? backgroundHeading;

    void OpenBackgroundRules()
    {
        Navigate(1);
        if (backgroundHeading == null) return;
        UpdateLayout();
        Scroll.ScrollToVerticalOffset(backgroundHeading.TranslatePoint(new System.Windows.Point(), Page).Y - 10);
    }

    string[] Candidates(string? game) => prefs.For(game).BackgroundApps
        .Where(p => BackgroundPolicy.Allowed(p, prefs.Games)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    void WatchBackground()
    {
        backgroundTimer.Stop();
        focusTimer.Stop();
        if (background != null)
            lastBackground = $"За сессию приоритет снижался {background.Changes} раз. " +
                (Pending ? "Требуется восстановление." : "Сессия завершена.") + "\n" + background.History;
        background = null;
        backgroundCpu = null;
        backgroundProblem = null;
        observed = active ? Candidates(playing) : [];
        if (observed.Length == 0) return;
        background = new(profile);
        backgroundCpu = new();
        backgroundTimer.Start();
        SampleWindows();
    }

    void PauseBackground(string? problem = null)
    {
        backgroundTimer.Stop();
        focusTimer.Stop();
        backgroundCpu = null;
        backgroundProblem = problem ?? "Управление фоном приостановлено до следующей сессии.";
        try { profile.ReleasePriorities(); }
        catch (Exception ex) { backgroundProblem += " Не все приоритеты восстановлены. " + ex.Message; }
        refreshBackground?.Invoke();
    }

    void CheckBackgroundFocus()
    {
        if (locked || closed || !active || background == null || backgroundCpu == null) return;
        try
        {
            int count = background.Count;
            background.Focus(BackgroundPolicy.ForegroundPid());
            if (background.Count == 0) focusTimer.Stop();
            if (background.Count != count) refreshBackground?.Invoke();
        }
        catch (Exception ex) { PauseBackground("Проверка фокуса остановлена. " + ex.Message); }
    }

    async void SampleWindows()
    {
        if (locked || samplingWindows || closed || !active || backgroundCpu is not { } meter || background is not { } session) return;
        var paths = observed;
        samplingWindows = true;
        try
        {
            var next = await Task.Run(() => BackgroundSample.Read(meter, paths));
            if (meter != backgroundCpu || closed || !active || locked) return;
            session.Update(next, BackgroundPolicy.ForegroundPid(), Environment.ProcessorCount);
            focusTimer.IsEnabled = session.Count > 0;
            refreshBackground?.Invoke();
        }
        catch (Exception ex)
        {
            if (meter == backgroundCpu && !closed) PauseBackground("Управление фоном остановлено. " + ex.Message);
        }
        finally { samplingWindows = false; }
    }

    void BackgroundPanel(string? game, GameProfile item, Action commit)
    {
        backgroundHeading = Section(item.Overrides?.Contains(nameof(item.BackgroundApps)) == true ? "Фоновые приложения   ·   Свой список" : "Фоновые приложения", Editable ? "+   Выбрать .exe" : null, () =>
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
        Add(Note("Снижаем приоритет на одну ступень только у выбранных окон. Два замера по 3 с подряд должны показать от 2% ЦП у приложения и от 75% в целом. При переходе в окно или спаде нагрузки возвращаем обычный приоритет."));
        if (Editable)
        {
            var panel = new StackPanel();
            var pick = new Button { Content = "Подобрать приложения" };
            pick.Click += async (_, _) =>
            {
                if (!Editable || pickerCancellation != null) return;
                using var cancel = new CancellationTokenSource();
                pickerCancellation = cancel;
                pick.IsEnabled = false;
                panel.Children.Clear();
                panel.Children.Add(Note("Измеряем нагрузку открытых окон около 6 секунд…"));
                var games = prefs.Games.ToArray();
                var capture = report;
                try
                {
                    var choices = await Task.Run(() => BackgroundPicker.Measure(games, capture, cancel.Token));
                    if (!cancel.IsCancellationRequested && Editable && !closed)
                        RenderBackgroundChoices(panel, choices, item, commit);
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                catch (Exception ex) { if (!cancel.IsCancellationRequested) { panel.Children.Clear(); panel.Children.Add(Note(ex.Message)); } }
                finally { pickerCancellation = null; pick.IsEnabled = true; }
            };
            Add(Card(Row("Выбор по нагрузке", "Измерим ЦП и память за 6 секунд. Вы решите, какие приложения могут уступить ресурсы игре.", pick, "\uE9D9"), 13));
            Add(panel);
        }
        if (background is { } session && (game == null || game == playing))
        {
            var status = Note("");
            var pause = Btn("Вернуть приоритеты", () => PauseBackground());
            pause.ToolTip = "Остановить управление фоном до следующей сессии. Другие настройки профиля останутся в силе.";
            refreshBackground = () =>
            {
                pause.IsEnabled = backgroundProblem == null;
                string total = session.Cpu?.ToString("F0") ?? "…";
                status.Text = (backgroundProblem ?? $"ЦП {total}%   ·   Снижено сейчас — {session.Count}   ·   За сессию — {session.Changes}") +
                    (session.History.Length == 0 ? "" : "\n" + session.History);
            };
            refreshBackground();
            Add(Card(Row(playing == null ? "Текущая сессия" : GameName(playing), "Возврат остановит управление фоном до следующей сессии.", pause)));
            Add(status);
        }
        else if (!active && game == null && lastBackground != null) Add(Note(lastBackground));
        foreach (var path in item.BackgroundApps)
        {
            var remove = Btn("Исключить", () => { item.BackgroundApps.Remove(path); commit(); });
            remove.IsEnabled = Editable;
            var name = LabelText(Path.GetFileName(path), 15, "Text", true);
            void ShowStatus() => name.Text = Path.GetFileName(path) +
                (backgroundCpu != null && background?.Owns(path) == true ? "   ·   Ниже обычного" : "");
            if (refreshBackground != null) { ShowStatus(); refreshBackground += ShowStatus; }
            Add(Card(Row(name, path, remove), 12));
        }
    }

    internal void RenderBackgroundChoices(StackPanel panel, BackgroundChoice[] choices, GameProfile item, Action commit)
    {
        panel.Children.Clear();
        var available = choices.Where(c => !item.BackgroundApps.Contains(c.Path, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (available.Length == 0)
        {
            panel.Children.Add(Note("Новых доступных окон нет. Можно выбрать EXE вручную."));
            return;
        }
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var apply = Btn("Добавить выбранные", () =>
        {
            if (!Editable || !selected.Any()) return;
            if (selected.Any(path => !File.Exists(path) || !BackgroundPolicy.Allowed(path, prefs.Games)))
                throw new InvalidOperationException("Список приложений изменился. Повторите замер.");
            item.BackgroundApps.AddRange(selected);
            commit();
        }, true);
        apply.IsEnabled = false;
        panel.Children.Add(Note("Сначала показаны окна с устойчивой нагрузкой. Высокое потребление памяти само по себе не приводит к снижению приоритета."));
        foreach (var choice in available)
        {
            var toggle = Toggle(choice.Path, false, on =>
            {
                if (on) selected.Add(choice.Path); else selected.Remove(choice.Path);
                apply.IsEnabled = selected.Count != 0;
            });
            panel.Children.Add(Card(Row(Path.GetFileName(choice.Path), choice.Summary + "\n" + choice.Path, toggle), 12, 6));
        }
        panel.Children.Add(Card(Row("Разрешить на время игры", "Без закрытия окон и завершения процессов.", apply)));
    }
}
