using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;

namespace WinBest;

public partial class MainWindow
{
    string taskSort = "Память";
    bool windowsOnly;
    bool groupProcesses = true;
    string search = "";
    List<TaskRow>? tasks;
    int sampleId;
    bool tenSeconds;
    void TasksPage()
    {
        StatusMetrics();
        Add(Card(Row("Фоновые приложения", "Выберите, каким окнам можно временно снизить приоритет во время игры.",
            Btn("Настроить фон", OpenBackgroundRules), "\uE9D9"), 12));
        Add(Note("GPU — самый занятый движок процесса. Диск — чтение и запись за выбранный интервал. В группе показаны суммы ЦП, диска и рабочих наборов, для GPU — максимум. Общая память может учитываться повторно. Прочерк означает отсутствие замера."));
        var find = new TextBox { Text = search, Background = BrushOf("Panel"), BorderBrush = BrushOf("Line"), Padding = new Thickness(10,8,10,8),
            Foreground = BrushOf("Text"), CaretBrush = BrushOf("Text"), Width = 170, VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "Поиск по имени или PID" };
        var list = new StackPanel();
        int limit = 30;
        HashSet<int> expanded = [];
        void Render()
        {
            if (tasks == null) return;
            list.Children.Clear();
            var matches = tasks.Where(t => (!windowsOnly || t.Window) && (t.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || t.Pid.ToString().Contains(search)));
            if (groupProcesses && !windowsOnly && string.IsNullOrWhiteSpace(search))
                matches = TaskRow.Group(matches);
            var ordered = matches.OrderByDescending(t => taskSort switch
            {
                "ЦП" => t.Cpu,
                "GPU" => t.Usage?.Engine?.Percent,
                "Диск" => t.Usage?.Read + t.Usage?.Write,
                _ => (double?)t.Memory
            }).ToArray();
            void Show(TaskRow t, bool nested = false)
            {
                var cpu = LabelText(t.Cpu.HasValue ? $"{t.Cpu:F1}% ЦП" : "—", 13, "Sub"); cpu.Width = 82;
                var ram = LabelText($"{t.Memory / 1048576d:N0} МиБ", 14, "Text", true); ram.Width = 105;
                var close = Btn("Закрыть", () =>
                {
                    if (!Confirm($"Отправить запрос на закрытие главного окна {t.Name} (PID {t.Pid})?\n\nНесохранённые данные могут быть потеряны. Это действие не входит в откат профиля.", "Закрытие окна")) return;
                    PcMonitor.AskToClose(t);
                    Refresh();
                });
                close.IsEnabled = t.Window;
                close.ToolTip = "Обычный запрос закрытия окна, без принудительного завершения";
                string gpu = t.Usage?.Engine is { } e ? $"{e.Percent:F1}% · {e.Type}" : "—";
                string disk = t.Usage?.Read is double read ? $"↓ {read:F2}   ↑ {t.Usage.Write:F2} МиБ/с" : "—";
                bool group = t.Children.Length > 0;
                var action = group ? Btn(expanded.Contains(t.Pid) ? "Скрыть" : "Состав", () =>
                {
                    if (!expanded.Remove(t.Pid)) expanded.Add(t.Pid);
                    Render();
                }) : close;
                string title = group ? $"{t.Name}   ·   {t.Children.Length} проц." : $"{t.Name}   ·   PID {t.Pid}";
                var line = Card(Row(title, $"GPU {gpu}     Диск {disk}", Horizontal(cpu, ram, action)), 12, 6);
                if (nested) line.Margin = new Thickness(28, 0, 0, 6);
                list.Children.Add(line);
                if (group && expanded.Contains(t.Pid))
                    foreach (var child in t.Children.OrderByDescending(x => x.Cpu)) Show(child, true);
            }
            foreach (var t in ordered.Take(limit)) Show(t);
            if (ordered.Length > limit) list.Children.Add(Btn("Показать ещё", () => { limit += 30; Render(); }));
            if (ordered.Length == 0) list.Children.Add(Note("Ничего не найдено."));
        }
        async void Refresh()
        {
            expanded.Clear();
            int id = ++sampleId;
            list.Children.Clear();
            list.Children.Add(Note("Измеряем нагрузку…"));
            tasks = null;
            try
            {
                var duration = tenSeconds ? 10000 : 1050;
                var result = await Task.Run(() => PcMonitor.Measure(duration));
                if (page != 3 || id != sampleId || closed) return;
                tasks = result; Render();
            }
            catch (Exception ex) { if (!closed) Error(ex); }
        }
        find.TextChanged += (_, _) => { search = find.Text; limit = 30; Render(); };
        Section("Активные процессы", "Обновить  ↻", Refresh);

        var interval = new Button { Content = tenSeconds ? "10 с" : "1 с", ToolTip = "Переключить интервал и обновить список" };
        interval.Click += (_, _) => { tenSeconds = !tenSeconds; interval.Content = tenSeconds ? "10 с" : "1 с"; Refresh(); };
        var controls = new WrapPanel();
        controls.Children.Add(Horizontal(LabelText("Поиск", 14, "Sub"), find));
        void SortButtons()
        {
            controls.Children.RemoveRange(1, controls.Children.Count - 1);
            foreach (var label in new[] { "Память", "ЦП", "GPU", "Диск" })
            {
                var button = Btn(label + (label == taskSort ? " ↓" : ""), () =>
                {
                    taskSort = label; limit = 30; SortButtons(); Render();
                }, taskSort == label);
                button.Margin = new Thickness(7, 0, 0, 0);
                controls.Children.Add(button);
            }
            interval.Margin = new Thickness(8, 0, 12, 0);
            controls.Children.Add(interval);
            controls.Children.Add(Horizontal(Toggle("Группы", groupProcesses, value => { groupProcesses = value; Render(); }), LabelText("Группы   ", 13)));
            controls.Children.Add(Horizontal(Toggle("Только окна", windowsOnly, value => { windowsOnly = value; Render(); }), LabelText("Только окна", 13)));
        }
        SortButtons();
        controls.Margin = new Thickness(0, 0, 0, 16);
        Add(controls);
        Add(list); Refresh();
    }

    void AppsPage()
    {
        Add(Note("Проверьте, чем вы действительно пользуетесь. Удаление выполняется средствами Windows и не входит в откат профиля. Сначала сохраните локальные данные."));
        Add(Card(Row("Установленные приложения", "Полный список программ, включая классические приложения.", Settings("appsfeatures"), "\uE71D")));
        Section("Что можно убрать, если не используете", "Обновить  ↻", () => Navigate(4));
        Add(Note("Список основан на установленных пакетах. Частота использования не отслеживается. Удаление само по себе не гарантирует прироста FPS."));
        var packages = Package.Installed().ToArray();
        if (packages.Length == 0) Add(Note("В выборочном списке нет совпадений. Проверьте полный список в Windows."));
        foreach (var p in packages) Add(Card(Row(p.Name + "   ·   " + p.Purpose, p.Advice, Settings("appsfeatures-app?" + p.Family, "Управление  ↗")), 13));
        Section("Автозагрузка");
        Add(Card(Row("Управление запуском", "Проверить, какие программы запускаются при входе.", Settings("startupapps"), "\uE7E8")));
        Add(Note("Ниже — записи Run и ярлыки из папок автозагрузки. Список может содержать отключённые элементы. Статус проверяйте в Windows."));
        var rows = new StackPanel();
        foreach (var item in PcMonitor.Startup())
        {
            var row = Row(item.Name, PcReview.Suggestion(item.Name) ?? "", LabelText(item.Source, 13, "Sub"));
            row.Margin = new Thickness(0, 6, 0, 6); rows.Children.Add(row);
        }
        Add(Card(rows));
    }

    void SettingsPage()
    {
        Add(Note("Эти параметры меняются вручную в Windows и сохраняются независимо от игрового профиля WinBest."));
        foreach (var (title, detail, uri, icon) in new[]
        {
            ("Графика", "Выберите GPU для конкретной игры. Проверьте его загрузку в игре.", "display-advancedgraphics", "\uE7F4"),
            ("Игровой режим Windows", "Проверьте встроенный игровой режим системы.", "gaming-gamemode", "\uE7FC"),
            ("Запись игр", "Проверьте, нужна ли фоновая запись последних моментов.", "gaming-gamedvr", "\uE714"),
            ("Питание", "Сравнивайте результаты при одинаковом питании и температуре.", "powersleep", "\uE945"),
            ("Частота экрана", "Проверьте выбранную частоту обновления монитора.", "display-advanced", "\uE7F4"),
            ("Визуальные эффекты", "Дополнительные параметры анимации и прозрачности.", "easeofaccess-visualeffects", "\uE790")
        }) Add(Card(Row(title, detail, Settings(uri), icon)));
        Section("Устройство");
        Add(Note($"WinBest 0.10   ·   Windows {Environment.OSVersion.Version.Build}   ·   {string.Join("  /  ", PcMonitor.Graphics())}"));
        Section("Безопасность");
        Add(Note("Чтобы оценить нагрузку Microsoft Defender, найдите MsMpEng в разделе «Процессы». Единичный пик во время сканирования не показывает постоянную нагрузку. WinBest не меняет защиту и исключения."));
    }
}
