using System.Windows;
using System.Windows.Controls;



namespace WinBest;

public partial class MainWindow
{
    Button SessionButton()
    {
        var b = Btn(active ? "Вернуть настройки" : "Включить профиль", () => { if (active) Stop(); else Start(false); }, true);
        b.IsEnabled = !Pending && (active || prefs.Effects.Count > 0);
        b.Height = 41;
        b.Padding = new Thickness(19, 0, 19, 0);
        return b;
    }

    void Dashboard()
    {
        var hero = new Grid { Height = 206, Margin = new Thickness(0, 0, 0, 10) };
        hero.Children.Add(new Landscape());
        var content = new StackPanel { Margin = new Thickness(27, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        content.Children.Add(LabelText(active ? "ИГРОВОЙ РЕЖИМ" : "ИГРОВОЙ ПРОФИЛЬ", 12, "Accent", true));
        content.Children.Add(LabelText(active ? "Профиль включён" : "Подготовка к игре", 30, "Text", true, new Thickness(0, 6, 0, 4)));
        string info = active ? (profile.Exists ? "Исходные значения сохранены" : "Ожидание нагрузки или изменений") :
            $"Выбрано эффектов — {prefs.Effects.Count} из {WinBest.Effect.All.Length}    ·    " + (Auto ? "Автоматически" : "Вручную");
        content.Children.Add(LabelText(info, 14, "Text"));
        var config = Btn("Настроить", () => Navigate(1));
        config.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(34, 255, 255, 255));
        config.Height = 41;
        var actions = Horizontal(SessionButton(), config);
        actions.Margin = new Thickness(0, 22, 0, 0);
        content.Children.Add(actions);
        hero.Children.Add(content);
        Add(hero);
        Section("Состояние системы", "Все процессы  →", () => Navigate(3));
        var cpu = LabelText("—", 27, "Text", true);
        var ram = LabelText("—", 27, "Text", true);
        var count = LabelText("—", 27, "Text", true);
        var usage = LabelText("", 13, "Sub");
        var power = LabelText("", 13, "Sub");
        var cpuGraph = new Spark { Ink = BrushOf("Accent"), Width = 96, Height = 39 };
        var ramGraph = new Spark { Ink = BrushOf("Green"), Width = 96, Height = 39 };
        Border Metric(string label, string icon, TextBlock value, TextBlock detail, Spark? graph)
        {
            var stack = new StackPanel();
            stack.Children.Add(Horizontal(Glyph(icon, 16, label == "Память" ? "Green" : "Accent"), LabelText(label, 14, "Sub", true)));
            var middle = new DockPanel { Margin = new Thickness(0, 8, 0, 7) };
            if (graph != null) { DockPanel.SetDock(graph, Dock.Right); middle.Children.Add(graph); }
            middle.Children.Add(value); stack.Children.Add(middle); stack.Children.Add(detail);
            return Card(stack);
        }
        var chip = LabelText(PcMonitor.Processor, 13, "Sub");
        Add(Columns(Metric("Процессор", "\uE950", cpu, chip, cpuGraph),
            Metric("Память", "\uE964", ram, usage, ramGraph), Metric("Процессы", "\uE9D2", count, power, null)));
        update = s => {
            cpu.Text = s.Cpu.HasValue ? $"{s.Cpu:F0}%" : "…";
            ram.Text = $"{s.Ram:F0}%"; usage.Text = $"{s.Used:F1} из {s.Total:F1} ГиБ";
            count.Text = s.Processes.ToString(); power.Text = "Питание  ·  " + s.Power;
            cpuGraph.Plot(cpuHistory); ramGraph.Plot(ramHistory);
        };
        Section("Перед запуском");
        var rows = new StackPanel();
        rows.Children.Add(Row("Видеокарта для игры", string.Join("  /  ", PcMonitor.Graphics()), Settings("display-advancedgraphics", "Выбрать GPU  ↗"), "\uE7F4"));
        rows.Children.Add(new Border { Height = 1, Background = BrushOf("Line"), Margin = new Thickness(0, 14, 0, 14) });
        rows.Children.Add(Row("Фоновые приложения", "Проверьте автозагрузку и установленные программы.", Btn("Проверить  →", () => Navigate(4)), "\uE71D"));
        Add(Card(rows, 19));
    }

    void ProfilePage()
    {
        Add(Note("Общие настройки эффектов Windows. Индивидуальные параметры питания и эффектов доступны в разделе «Мои игры»."));
        if (playing != null && prefs.Profiles.ContainsKey(playing))
            Add(Note("Сейчас действует отдельный профиль " + GameName(playing) + ". Здесь показан общий набор."));
        var top = new StackPanel();
        top.Children.Add(Row(active ? "Профиль включён" : "Временные изменения",
            active && watch.OwnsSession ? "Ручная остановка также выключит автоматический режим." : "При закрытии WinBest вернёт исходные значения.", SessionButton(), "\uE945"));
        Add(Card(top));
        bool canEdit = !active && !Pending && !prefs.Auto;
        Section("Отключать во время игры", canEdit ? (prefs.Effects.Count == WinBest.Effect.All.Length ? "Снять выбор" : "Выбрать всё") : null,
            () => { prefs.Effects = prefs.Effects.Count == WinBest.Effect.All.Length ? [] : WinBest.Effect.All.Select(e => e.Id).ToList(); Save(); Navigate(1); });
        if (!canEdit) Add(Note("Для редактирования завершите сессию, восстановите снимок и отключите автоматику в разделе «Мои игры»."));
        var rows = new StackPanel();
        foreach (var e in WinBest.Effect.All)
        {
            if (rows.Children.Count > 0) rows.Children.Add(new Border { Height = 1, Background = BrushOf("Line"), Margin = new Thickness(0, 11, 0, 11) });
            var toggle = Toggle(e.Title, prefs.Effects.Contains(e.Id), on =>
            {
                if (on) prefs.Effects.Add(e.Id); else prefs.Effects.Remove(e.Id);
                Save(); Navigate(1);
            });
            toggle.IsEnabled = canEdit;
            var state = LabelText(effects.Read(e) ? "В Windows включено" : "В Windows выключено", 13, "Sub");
            rows.Children.Add(Row(e.Title, e.Detail, Horizontal(state, toggle)));
        }
        Add(Card(rows));
        Add(Note("Приложения с собственными анимациями могут игнорировать эти параметры. Профиль не завершает процессы и не удаляет файлы."));
    }

}
