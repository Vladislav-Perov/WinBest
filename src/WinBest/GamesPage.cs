using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace WinBest;

public partial class MainWindow
{
    internal string? editingGame;
    string? detectedCyberpunk;
    bool Editable => !active && !Pending && !prefs.Auto;
    static string GameName(string path) => Cyberpunk.IsGame(path) ? "Cyberpunk 2077" : Path.GetFileNameWithoutExtension(path);
    void ShowGame(string? path)
    {
        if (path != null && prefs.Games.Contains(path) && prefs.SelectedGame != path)
        {
            prefs.SelectedGame = path;
            Save();
        }
        if (path != null && captureCancellation == null)
        {
            diagnosticGame = path;
            diagnosticSelectionMade = true;
        }
        editingGame = path;
        Navigate(2);
        Scroll.ScrollToTop();
    }
    void AddGame(string path)
    {
        if (!Editable || !File.Exists(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            prefs.Games.Contains(path, StringComparer.OrdinalIgnoreCase) ||
            string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return;
        prefs.Games.Add(path);
        prefs.FilterBackgroundApps();
    }

    CheckBox AutoControl()
    {
        detectedCyberpunk ??= Cyberpunk.Detect();
        var paths = prefs.Watched();
        string? offer = prefs.Games.Count == 0 && prefs.Common.Enabled ? detectedCyberpunk : null;
        var auto = Toggle("Автоматический режим", prefs.Auto, on =>
        {
            if (on)
            {
                var proposed = offer == null ? paths : [offer];
                var groups = proposed.GroupBy(path =>
                {
                    var item = prefs.For(path);
                    var changes = item.Effects.Select(id => WinBest.Effect.Find(id).Title).ToList();
                    if (item.BoostAC) changes.Add("Максимальная производительность от сети");
                    if (item.Diagnose) changes.Add("Записать нагрузку до 10 минут");
                    changes.AddRange(item.BackgroundApps.Where(app => BackgroundPolicy.Allowed(app, prefs.Games.Concat(proposed)))
                        .Select(app => "Снизить приоритет при нагрузке от 2% — " + app));
                    return string.Join(", ", changes);
                });
                var text = string.Join("\n\n", groups.Select(g => string.Join("\n", g) + "\n→  " + g.Key));
                if (!Confirm((offer != null ? "Добавить найденный Cyberpunk 2077 и включить автоматический режим?\n\n" : "") +
                    "WinBest применит эти действия при запуске игр без повторного запроса. Эффекты отключатся на время сессии.\n\n" +
                    text + "\n\nПрофиль первой игры действует до выхода из последней. Разрешить?", "Автоматический режим"))
                { Navigate(page); return; }
                if (offer != null) AddGame(offer);
                if (!prefs.CanWatch()) { Navigate(page); return; }
            }
            suspended = false;
            prefs.Auto = on;
            Save(); ConfigureWatch(); Navigate(page);
        });
        auto.IsEnabled = !active && !Pending && !recoveryNeeded && (prefs.Auto || paths.Length > 0 || offer != null);
        return auto;
    }

    void GamesPage()
    {
        if (editingGame is string game && prefs.Games.Contains(game)) { GameDetails(game); return; }
        NvidiaRestore();
        Add(Note("Добавьте файлы запуска игр сразу списком. Все новые игры получат общий профиль. Отдельно меняйте только исключения."));
        Add(Card(Row("Автоматический режим", "Проверка раз в 4 с. Профиль первой игры действует до выхода из последней и ещё 12 с после обнаружения выхода.", AutoControl(), "\uE895")));
        if (active) Add(Card(Row("Профиль активен", watch.OwnsSession ? "Ручная остановка отключит автоматику." : "Ручная сессия.", SessionButton())));
        else if (prefs.Auto) Add(Note("Для редактирования выключите автоматический режим."));
        else if (prefs.Games.Count > 0 && prefs.Watched().Length == 0) Add(Note("Для запуска выберите диагностику, питание, эффекты или фоновые приложения хотя бы в одном профиле."));

        detectedCyberpunk ??= Cyberpunk.Detect();
        if (detectedCyberpunk is string found && !prefs.Games.Contains(found, StringComparer.OrdinalIgnoreCase))
        {
            var add = Btn("Добавить игру", () => { AddGame(found); Save(); Navigate(2); }, true);
            add.IsEnabled = Editable;
            Add(Card(Row("Cyberpunk 2077   ·   Найдено в Steam", found, add, "\uE7FC")));
        }

        Section("Список игр", Editable ? "+   Добавить игру" : null, () =>
        {
            var dialog = new OpenFileDialog { Filter = "Приложения (*.exe)|*.exe", Multiselect = true };
            if (dialog.ShowDialog(this) != true) return;
            foreach (var path in dialog.FileNames) AddGame(path);
            Save(); Navigate(2);
        });
        if (prefs.Games.Count == 0) Add(Note("Пока нет добавленных игр."));
        foreach (var path in prefs.Games)
        {
            var info = prefs.For(path);
            var open = Btn("Исключения", () => ShowGame(path));
            var remove = Btn("Убрать", () =>
            {
                if (!Confirm("Убрать из списка и удалить настройки WinBest для " + path + "? Файлы игры сохранятся.", "Удаление профиля")) return;
                prefs.Games.Remove(path); prefs.Profiles.Remove(path);
                if (prefs.SelectedGame == path) prefs.SelectedGame = null;
                Save(); Navigate(2);
            });
            remove.IsEnabled = Editable;
            var home = Btn("На главную", () =>
            {
                prefs.SelectedGame = path;
                Save();
                if (captureCancellation == null) { diagnosticGame = path; diagnosticSelectionMade = true; }
                Navigate(0);
            });
            home.IsEnabled = !active;
            Add(Card(Row(GameName(path), path + "\n" + (prefs.Profiles.ContainsKey(path) ? "Есть исключения" : "Общий профиль") +
                $"   ·   Эффекты {info.Effects.Count}" + (info.BoostAC ? "   ·   Питание от сети" : ""), Horizontal(home, open, remove), "\uE7FC")));
        }
        Add(Note("Если Windows запрещает чтение пути процесса, используйте ручной режим. Программа не добавляет себя в автозагрузку."));
    }

    void GameDetails(string game)
    {
        var item = prefs.For(game);
        Section(GameName(game), "На главный экран  →", () => Navigate(0));
        var start = Btn("Включить профиль", () => Start(false, game), true);
        start.IsEnabled = !recoveryNeeded && !active && !Pending && item.Enabled;
        Add(Card(Row("Вручную", game, active ? SessionButton() : start, "\uE7FC")));
        if (!Editable) Add(Note("Чтобы редактировать профиль, остановите сессию, восстановите снимок и отключите автоматику."));
        if (prefs.Profiles.ContainsKey(game))
        {
            var reset = Btn("Вернуть общий профиль", () =>
            {
                if (!Confirm("Удалить все исключения для " + GameName(game) + "? Настройки NVIDIA сохранятся.", "Вернуть общий профиль?")) return;
                prefs.Profiles.Remove(game); Save(); Navigate(2);
            });
            reset.IsEnabled = Editable;
            Add(Card(Row("Свои настройки", "Переопределённые параметры отмечены ниже. Остальные наследуются.", reset)));
        }
        else Add(Note("Действует общий профиль. Измените только те параметры, которые нужны этой игре."));
        ProfileRules(game, item);
        if (Cyberpunk.IsGame(game))
        {
            if (Editable && !item.Enabled) Add(Note("Для первого сравнения пройдите тест без изменений. Затем включите только питание от сети и нажмите «Включить профиль». Графику оставьте прежней."));
            Section("Сохранённая графика", "Перечитать  ↻", () => Navigate(2));
            try { Add(Card(Row("Cyberpunk 2077", string.Join("\n", Cyberpunk.Describe()), Settings("display-advancedgraphics", "GPU  ↗")))); }
            catch (Exception ex) { Add(Note("Настройки игры не удалось прочитать. " + ex.Message)); }
        }
        Add(Card(Row("Записать нагрузку", "Запустите запись перед прохождением одинаковой сцены.", Btn("Диагностика  →", () => { if (captureCancellation == null) diagnosticGame = game; Navigate(7); }))));
        NvidiaPanel(game);
        ProfileExtras(game, item);
    }
}
