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
        editingGame = path;
        Navigate(2);
        Scroll.ScrollToTop();
    }
    void AddGame(string path)
    {
        if (!Editable || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            prefs.Games.Contains(path, StringComparer.OrdinalIgnoreCase) ||
            string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return;
        prefs.Games.Add(path);
        foreach (var settings in prefs.Profiles.Values) settings.BackgroundApps.RemoveAll(app => !BackgroundPolicy.Allowed(app, prefs.Games));
        if (Cyberpunk.IsGame(path)) prefs.Profiles[path] = new() { Smooth = true };
    }

    string ApprovalText()
    {
        var entries = prefs.Watched().Select(path =>
        {
            var profile = prefs.For(path);
            var changes = profile.Effects.Select(id => WinBest.Effect.Find(id).Title).ToList();
            if (profile.BoostAC) changes.Add("Максимальная производительность от сети");
            if (profile.Diagnose) changes.Add("Записать нагрузку до 10 минут");
            changes.AddRange(Candidates(path).Select(app => "Снизить приоритет при нагрузке от 2% — " + app));
            return GameName(path) + " — " + string.Join(", ", changes);
        });
        return "При обнаружении игры WinBest применит эти действия без повторного запроса. Для эффектов — отключение на время сессии.\n\n"
            + string.Join("\n\n", entries.Distinct()) + "\n\nПрофиль первой обнаруженной игры действует до выхода из последней. Разрешить?";
    }
    void GamesPage()
    {
        if (editingGame is string game && prefs.Games.Contains(game)) { GameDetails(game); return; }
        NvidiaRestore();
        Add(Note("Выберите .exe самой игры. Можно включить её профиль вручную или оставить WinBest свёрнутым для автоматического запуска."));
        var auto = Toggle("Автоматический режим", prefs.Auto, on =>
        {
            suspended = false;
            prefs.Auto = on && Confirm(ApprovalText(), "Автоматический профиль");
            Save(); ConfigureWatch(); Navigate(2);
        });
        auto.IsEnabled = !active && !Pending && (prefs.Auto || prefs.Watched().Length > 0);
        Add(Card(Row("Автоматический режим", "Проверка раз в 4 с. Профиль первой игры сохраняется до выхода из последней и ещё 12 с после обнаружения выхода.", auto, "\uE895")));
        if (active) Add(Card(Row("Профиль активен", watch.OwnsSession ? "Ручная остановка отключит автоматику." : "Ручная сессия.", SessionButton())));
        else if (prefs.Auto) Add(Note("Для редактирования выключите автоматический режим."));
        else if (prefs.Games.Count > 0 && prefs.Watched().Length == 0) Add(Note("Для запуска выберите диагностику, питание, эффекты или фоновые приложения хотя бы в одном профиле."));

        detectedCyberpunk ??= Cyberpunk.Detect();
        if (detectedCyberpunk is string found && !prefs.Games.Contains(found, StringComparer.OrdinalIgnoreCase))
        {
            var add = Btn("Добавить профиль", () => { AddGame(found); Save(); ShowGame(found); }, true);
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
            var open = Btn("Профиль", () => ShowGame(path));
            var remove = Btn("Убрать", () =>
            {
                if (!Confirm("Убрать из списка и удалить настройки WinBest для " + path + "? Файлы игры сохранятся.", "Удаление профиля")) return;
                prefs.Games.Remove(path); prefs.Profiles.Remove(path); Save(); Navigate(2);
            });
            remove.IsEnabled = Editable;
            Add(Card(Row(GameName(path), path + "\n" + (prefs.Profiles.ContainsKey(path) ? info.Goal : "Общий профиль") +
                $"   ·   Эффекты {info.Effects.Count}" + (info.BoostAC ? "   ·   Питание от сети" : ""), Horizontal(open, remove), "\uE7FC")));
        }
        Add(Note("Если Windows запрещает чтение пути процесса, используйте ручной режим. Программа не добавляет себя в автозагрузку."));
    }

    void GameDetails(string game)
    {
        var item = prefs.For(game);
        void Commit()
        {
            prefs.Profiles[game] = item;
            Save(); Navigate(2);
        }
        Section(GameName(game), "←   Все игры", () => ShowGame(null));
        var start = Btn("Включить профиль", () => Start(false, game), true);
        start.IsEnabled = !active && !Pending && item.Enabled;
        Add(Card(Row("Вручную", game, active ? SessionButton() : start, "\uE7FC")));
        if (!Editable) Add(Note("Чтобы редактировать профиль, остановите сессию, восстановите снимок и отключите автоматику."));
        void Switch(string title, string detail, bool current, Action<bool> set)
        {
            var toggle = Toggle(title, current, on => { set(on); Commit(); });
            toggle.IsEnabled = Editable;
            Add(Card(Row(title, detail, toggle), 13));
        }
        Switch("Цель — " + item.Goal, "Включите для анализа просадок. Выключите для оценки среднего FPS. Выбор меняет рекомендации.", item.Smooth, v => item.Smooth = v);
        string current;
        try { current = PowerMode.Describe(new PowerMode().Read()); }
        catch { current = "недоступно"; }
        Switch("Максимальная производительность от сети", $"Настройка Windows — {current}. Возможен рост нагрева и шума. При старте от батареи пропускается.", item.BoostAC, v => item.BoostAC = v);
        if (Cyberpunk.IsGame(game))
        {
            if (Editable && !item.Enabled) Add(Note("Для первого сравнения пройдите тест без изменений. Затем включите только питание от сети и нажмите «Включить профиль». Графику оставьте прежней."));
            Section("Сохранённая графика", "Перечитать  ↻", () => Navigate(2));
            try { Add(Card(Row("Cyberpunk 2077", string.Join("\n", Cyberpunk.Describe()), Settings("display-advancedgraphics", "GPU  ↗")))); }
            catch (Exception ex) { Add(Note("Настройки игры не удалось прочитать. " + ex.Message)); }
        }
        Switch("Диагностика при включении профиля", "До 10 минут, пока действует профиль. В Cyberpunk запись завершится после первого встроенного теста. Отчёт заменит предыдущий.", item.Diagnose, v => item.Diagnose = v);
        Add(Card(Row("Записать нагрузку", "Запустите запись перед прохождением одинаковой сцены.", Btn("Диагностика  →", () => { if (captureCancellation == null) diagnosticGame = game; Navigate(7); }))));
        NvidiaPanel(game);
        BackgroundPanel(game, item, Commit);
        Section("Отключать во время игры", Editable && prefs.Profiles.ContainsKey(game) ? "Вернуться к общему профилю" : null,
            () => { prefs.Profiles.Remove(game); Save(); Navigate(2); });
        var rows = new StackPanel();
        foreach (var effect in WinBest.Effect.All)
        {
            var toggle = Toggle(effect.Title, item.Effects.Contains(effect.Id), on =>
            {
                if (on) item.Effects.Add(effect.Id); else item.Effects.Remove(effect.Id);
                Commit();
            });
            toggle.IsEnabled = Editable;
            var row = Row(effect.Title, "", toggle);
            row.Margin = new Thickness(0, 6, 0, 6); rows.Children.Add(row);
        }
        Add(Card(rows));
    }
}

