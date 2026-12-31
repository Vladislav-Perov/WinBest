using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;



namespace WinBest;

public partial class MainWindow
{
    Button SessionButton()
    {
        var b = Btn(active ? "Завершить профиль" : "Включить профиль", () => { if (active) Stop(); else Start(false); }, true);
        b.IsEnabled = !recoveryNeeded && !Pending && (active || prefs.Common.Enabled);
        b.Height = 41;
        b.Padding = new Thickness(19, 0, 19, 0);
        return b;
    }

    internal string? HomeGame => active ? playing :
        prefs.Games.FirstOrDefault(g => string.Equals(g, prefs.SelectedGame, StringComparison.OrdinalIgnoreCase))
        ?? prefs.Games.FirstOrDefault();

    void Dashboard()
    {
        detectedCyberpunk ??= Cyberpunk.Detect();
        var shortcut = HomeGame ?? detectedCyberpunk;
        var dock = new Grid();
        dock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.46, GridUnitType.Star), MinWidth = 466, MaxWidth = 620 });
        dock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.54, GridUnitType.Star) });
        var tiles = new StackPanel();
        dock.Children.Add(tiles);
        var launch = new StackPanel();
        var mode = Horizontal(Glyph("\uE7FC", 20), LabelText(active ? "Профиль активен" :
            Auto ? "Ожидание запуска игры" : "Ручной режим", 15, "Accent", true));
        launch.Children.Add(mode);
        var name = LabelText("Игровой режим", 35, "Text", true, new Thickness(0,14,0,9));
        name.FontFamily = (System.Windows.Media.FontFamily)FindResource("Display");
        launch.Children.Add(name);
        string info = active ? playing != null ? GameName(playing) : "Общий профиль" :
            prefs.Games.Count == 0 ? "Ручной запуск применяет общий профиль" :
            $"Игр в библиотеке — {prefs.Games.Count}     ·     С исключениями — {prefs.Profiles.Count}";
        launch.Children.Add(LabelText(info, 15, "Sub"));
        var manual = CommandButton(active ? "Завершить профиль" : "Включить вручную", active ? "\uE71A" : "\uE768",
            () => { if (active) Stop(); else Start(false); }, true);
        manual.ToolTip = !active && !prefs.Common.Enabled ? "Выберите действия в общем профиле" : active ? "Вернуть временные изменения" : "Применить общий профиль без привязки к игре";
        manual.IsEnabled = active || prefs.Common.Enabled && !Pending && !recoveryNeeded;
        var config = CommandButton("Настроить", "\uE9E9", () => Navigate(1));
        var actions = Horizontal(manual, config);
        actions.Margin = new Thickness(0,20,0,18);
        launch.Children.Add(actions);
        var auto = AutoControl();
        var autoLine = new DockPanel();
        DockPanel.SetDock(auto, Dock.Right);
        autoLine.Children.Add(auto);
        string caption = !active && !prefs.Auto && !prefs.CanWatch() && prefs.Games.Count > 0 ? "Нет игр с выбранными действиями" :
            !auto.IsEnabled && prefs.Games.Count == 0 ? "Добавьте игры для автоматики" :
            !prefs.Auto && prefs.Games.Count == 0 ? "Выбрать игры для автоматики" : "Включать при запуске игр";
        autoLine.Children.Add(LabelText(caption, 14, "Text", true));
        launch.Children.Add(autoLine);
        tiles.Children.Add(GlassTile(launch));

        var health = new StackPanel();
        var header = new DockPanel();
        var processes = InlineAction("Проверить ПК  →", () => Navigate(8));
        DockPanel.SetDock(processes, Dock.Right);
        header.Children.Add(processes);
        header.Children.Add(LabelText("Состояние системы", 19, "Text", true));
        health.Children.Add(header);
        var cpu = LabelText("…", 24, "Text", true);
        var ram = LabelText("…", 24, "Text", true);
        var count = LabelText("…", 24, "Text", true);
        StackPanel Metric(string title, TextBlock value)
        {
            var box = new StackPanel();
            box.Children.Add(LabelText(title, 14, "Sub"));
            box.Children.Add(value);
            return box;
        }
        var values = Columns(Metric("ЦП", cpu), Metric("ОЗУ", ram), Metric("Процессы", count));
        values.Margin = new Thickness(0,10,0,10);
        health.Children.Add(values);
        var gamesRow = new DockPanel();
        var library = InlineAction("Мои игры  →", () => ShowGame(null));
        DockPanel.SetDock(library, Dock.Right);
        gamesRow.Children.Add(library);
        if (shortcut != null && File.Exists(shortcut))
        {
            var quick = InlineAction("▷   Запустить " + GameName(shortcut), () => LaunchGame(shortcut));
            quick.HorizontalAlignment = HorizontalAlignment.Left;
            quick.ToolTip = shortcut;
            quick.IsEnabled = !Pending && !recoveryNeeded;
            gamesRow.Children.Add(quick);
        }
        else gamesRow.Children.Add(LabelText("Добавьте игры для быстрого запуска", 13, "Sub"));
        health.Children.Add(gamesRow);
        var tile = GlassTile(health, 21);
        tile.Margin = new Thickness(0,16,0,16);
        tiles.Children.Add(tile);
        Add(dock);
        HomeReport();
        update = s =>
        {
            cpu.Text = s.Cpu.HasValue ? $"{s.Cpu:F0}%" : "…";
            ram.Text = $"{s.Ram:F0}%";
            ram.ToolTip = $"{s.Used:F1} из {s.Total:F1} ГиБ";
            count.Text = s.Processes.ToString();
        };
    }

    void LaunchGame(string path)
    {
        if (Pending || !File.Exists(path)) return;
        if (prefs.Library.TryGetValue(path, out var title) && title.LaunchUri(path) is { } uri)
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
            return;
        }
        if (title == null && string.Equals(path, detectedCyberpunk, StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo("steam://rungameid/1091500") { UseShellExecute = true });
            return;
        }
        if (!prefs.Games.Contains(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
        string prompt = title?.Store == GameTitle.Gog ? "Запустить EXE напрямую без GOG GALAXY и параметров запуска?" : "Запустить игру из выбранного файла?";
        if (!Confirm($"{prompt}\n\n{path}", "Запуск игры")) return;
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! })?.Dispose();
    }

}
