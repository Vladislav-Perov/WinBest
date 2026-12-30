using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace WinBest;

public partial class MainWindow
{
    CancellationTokenSource? steamCancellation;
    SteamScan? steamScan;
    string? steamError;
    readonly Dictionary<SteamGame, string> selectedSteam = [];
    SteamGame? pickingExe;
    string steamFilter = "";
    int steamOffset;

    async void OpenSteam()
    {
        steamCancellation?.Cancel();
        using var cts = new CancellationTokenSource();
        steamCancellation = cts;
        steamScan = null;
        steamError = null;
        steamFilter = "";
        pickingExe = null;
        steamOffset = 0;
        selectedSteam.Clear();
        Navigate(9);
        try
        {
            var result = await Task.Run(() => SteamLibrary.Scan(SteamLibrary.Locate(), cts.Token), cts.Token);
            if (!cts.IsCancellationRequested && !closed) DisplaySteam(result);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && !closed) { steamError = ex.Message; Navigate(9); }
        }
        finally { if (steamCancellation == cts) steamCancellation = null; }
    }

    internal void DisplaySteam(SteamScan scan)
    {
        steamScan = scan;
        selectedSteam.Clear();
        foreach (var game in scan.Games)
            if (!prefs.AlreadyAdded(game) && game.Suggested != null) selectedSteam[game] = game.Suggested;
        Navigate(9);
    }

    void AddSteamSelection(bool automate)
    {
        if (!Editable || recoveryNeeded || selectedSteam.Count == 0) return;
        var next = prefs.WithSteamGames(selectedSteam.Select(p => (p.Key, p.Value)));
        if (next.Games.Count == prefs.Games.Count) return;
        if (automate)
        {
            if (!next.CanWatch() || !ApproveAutomation(next)) return;
            if (selectedSteam.Any(p => !SteamLibrary.ValidChoice(p.Key, p.Value)))
                throw new InvalidOperationException("Путь к игре изменился. Обновите список Steam.");
            next.Auto = true;
        }
        Storage.Save(preferencesPath, next);
        prefs = next;
        suspended = false;
        selectedSteam.Clear();
        steamScan = null;
        ConfigureWatch();
        ShowGame(null);
    }

    void SteamPage()
    {
        bool canEdit = Editable && !recoveryNeeded;
        if (steamScan is not { } scan)
        {
            Add(Card(Row(steamError == null ? "Ищем установленные игры…" : "Не удалось прочитать библиотеку",
                steamError ?? "Проверяем локальные записи Steam. Игры не запускаются.",
                steamError == null ? Btn("Отмена", () => ShowGame(null)) : Btn("Повторить", OpenSteam))));
            return;
        }
        var fresh = scan.Games.Where(g => !prefs.AlreadyAdded(g)).ToArray();
        int existing = scan.Games.Length - fresh.Length;
        var refresh = Btn("Обновить", OpenSteam);
        string info = $"Библиотек — {scan.Libraries}    ·    Найдено игр — {scan.Games.Length}    ·    Уже добавлено — {existing}";
        Add(Card(Row(scan.Libraries == 0 ? "Steam не найден" : "На этом компьютере", info, refresh, "\uE7FC")));
        if (scan.Errors > 0 || scan.Missing > 0 || scan.Ignored > 0)
            Add(Note($"Пропущено программ и компонентов — {scan.Ignored}. Без доступного EXE — {scan.Missing}. Ошибок чтения — {scan.Errors}."));
        if (fresh.Length == 0)
        {
            Add(Card(Row("Нет новых игр", "В «Мои игры» можно выбрать файл запуска вручную.", Btn("Мои игры", () => ShowGame(null)))));
            return;
        }
        if (canEdit && !prefs.Common.Enabled) Add(Note("В общем профиле нет выбранных действий. Для автоматики выберите хотя бы одно действие."));
        if (!canEdit) Add(Note("Чтобы добавить игры, завершите профиль, восстановите настройки и выключите автоматику в «Мои игры»."));
        else Add(Note("Отмечены игры с однозначным EXE. Проверьте остальные вручную. Все выбранные игры получат общий профиль. Игры не запустятся."));
        var count = LabelText("", 17, "Text", true);
        var review = LabelText("", 14, "Sub");
        var add = Btn("Добавить", () => AddSteamSelection(false), true);
        var enable = Btn("Добавить и включить автоматику", () => AddSteamSelection(true));
        enable.ToolTip = "Перед включением появится список игр и действий для подтверждения";
        var clear = InlineAction("Снять все", () => { selectedSteam.Clear(); Navigate(9); });
        clear.IsEnabled = canEdit;
        void Sync()
        {
            count.Text = $"Всего выбрано — {selectedSteam.Count} из {fresh.Length}";
            review.Text = $"Для проверки — {fresh.Count(g => g.Suggested == null && !selectedSteam.ContainsKey(g))}";
            add.IsEnabled = canEdit && selectedSteam.Count > 0;
            enable.IsEnabled = add.IsEnabled && prefs.Common.Enabled;
        }
        Sync();
        var actions = new DockPanel();
        var group = Horizontal(clear, add, enable);
        DockPanel.SetDock(group, Dock.Right);
        actions.Children.Add(group);
        actions.Children.Add(count);
        Add(GlassTile(actions, 16));

        var find = new TextBox { Text = steamFilter, Width = 235, Padding = new Thickness(12,7,12,7),
            Background = BrushOf("Panel"), BorderBrush = BrushOf("Line"), Foreground = BrushOf("Text"), CaretBrush = BrushOf("Text"),
            ToolTip = "Название игры или часть пути" };
        bool Matches(SteamGame g) => g.Title.Name.Contains(steamFilter, StringComparison.OrdinalIgnoreCase) ||
            g.Options.Any(path => path.Contains(steamFilter, StringComparison.OrdinalIgnoreCase));
        var all = Btn("Выбрать однозначные", () =>
        {
            foreach (var game in fresh)
                if (game.Suggested != null && Matches(game)) selectedSteam.TryAdd(game, game.Suggested);
            Navigate(9);
        });
        System.Windows.Automation.AutomationProperties.SetName(find, "Поиск игр Steam");
        var tools = Horizontal(LabelText("Поиск"), find, all, review);
        tools.Margin = new Thickness(0, 15, 0, 15);
        Add(tools);
        var rows = new StackPanel();
        Add(rows);
        void Render()
        {
            rows.Children.Clear();
            var matches = fresh.Where(Matches).OrderBy(g => g.Suggested != null).ToArray();
            all.IsEnabled = canEdit && matches.Any(g => g.Suggested != null);
            if (steamFilter.Length > 0) rows.Children.Add(Note("Поиск не снимает отметки. При добавлении сохранятся все выбранные игры, в том числе скрытые поиском."));
            if (matches.Length == 0) { rows.Children.Add(Note("Совпадений нет.")); return; }
            const int perPage = 24;
            if (steamOffset >= matches.Length) steamOffset = 0;
            if (matches.Length > perPage)
            {
                var prev = Btn("←", () => { steamOffset -= perPage; Render(); });
                var next = Btn("→", () => { steamOffset += perPage; Render(); });
                prev.IsEnabled = steamOffset > 0;
                next.IsEnabled = steamOffset + perPage < matches.Length;
                var nav = Horizontal(prev, LabelText($"{steamOffset + 1}–{Math.Min(matches.Length, steamOffset + perPage)} из {matches.Length}"), next);
                nav.Margin = new Thickness(0,0,0,12);
                rows.Children.Add(nav);
            }
            foreach (var game in matches.Skip(steamOffset).Take(perPage))
            {
                bool picked = selectedSteam.TryGetValue(game, out var path);
                var current = path ?? (game.Options.Length == 1 ? game.Options[0] : game.Suggested);
                bool manual = game.Suggested == null;
                var check = Toggle(game.Title.Name, picked, on =>
                {
                    if (on && current != null) selectedSteam[game] = current;
                    else selectedSteam.Remove(game);
                    Sync();
                    if (manual) Render();
                });
                check.IsEnabled = canEdit && current != null;
                FrameworkElement control = check;
                if (game.Options.Length > 1)
                {
                    var choose = Btn(pickingExe == game ? "Свернуть" : "Выбрать EXE", () =>
                    {
                        pickingExe = pickingExe == game ? null : game;
                        Render();
                    });
                    choose.IsEnabled = canEdit;
                    control = Horizontal(choose, check);
                }
                string detail = current ?? string.Join("   /   ", game.Options.Select(f => Path.GetRelativePath(game.Folder, f)));
                var line = Row(game.Title.Name + (manual && !picked ? "   ·   Проверить EXE" : ""), detail, control);
                var entry = new StackPanel();
                entry.Children.Add(line);
                if (pickingExe == game)
                {
                    foreach (var option in game.Options)
                    {
                        var pick = InlineAction(Path.GetRelativePath(game.Folder, option), () =>
                        {
                            selectedSteam[game] = option;
                            pickingExe = null;
                            Render(); Sync();
                        });
                        pick.ToolTip = option;
                        pick.HorizontalContentAlignment = HorizontalAlignment.Left;
                        pick.IsEnabled = canEdit;
                        entry.Children.Add(pick);
                    }
                }
                rows.Children.Add(Card(entry, 14, 8));
            }
        }
        find.TextChanged += (_, _) => { steamFilter = find.Text; steamOffset = 0; Render(); };
        Render();
    }

    bool ApproveAutomation(Preferences next)
    {
        var groups = next.Watched().GroupBy(path =>
        {
            var item = next.For(path);
            var changes = item.Effects.Select(id => WinBest.Effect.Find(id).Title).ToList();
            if (item.BoostAC) changes.Add("Максимальная производительность от сети");
            if (item.Diagnose) changes.Add("Записать нагрузку до 10 минут");
            changes.AddRange(item.BackgroundApps.Where(app => BackgroundPolicy.Allowed(app, next.Games))
                .Select(app => "Снизить приоритет при нагрузке от 2% — " + app));
            return string.Join("\n• ", changes);
        });
        var content = new DockPanel { Margin = new Thickness(22) };
        var dialog = new Window
        {
            Title = "Автоматический режим", Owner = this, ShowInTaskbar = false, Content = content,
            Background = BrushOf("Bg"), Width = Math.Min(760, ActualWidth - 40), Height = Math.Min(640, ActualHeight - 40),
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var intro = Note("Проверьте пути и разрешённые действия. При запуске первой игры WinBest применит профиль без нового запроса и вернёт настройки после выхода из последней игры.");
        DockPanel.SetDock(intro, Dock.Top); content.Children.Add(intro);
        var cancel = Btn("Отмена", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        var footer = Horizontal(cancel, Btn("Разрешить автоматику", () => dialog.DialogResult = true, true));
        footer.Margin = new Thickness(0,14,0,0);
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(footer, Dock.Bottom); content.Children.Add(footer);
        var list = new StackPanel();
        foreach (var group in groups)
        {
            var text = Note("Игры\n" + string.Join("\n", group) + "\n\nДействия на время игры\n• " + group.Key);
            text.Margin = new Thickness(0);
            list.Children.Add(Card(text));
        }
        content.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });
        return dialog.ShowDialog() == true;
    }
}
