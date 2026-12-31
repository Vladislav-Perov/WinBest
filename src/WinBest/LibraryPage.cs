using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace WinBest;

public partial class MainWindow
{
    CancellationTokenSource? libraryCancellation;
    LibraryScan? libraryScan;
    string? libraryError;
    readonly Dictionary<LibraryGame, string> selectedLibrary = [];
    LibraryGame? pickingExe;
    string libraryFilter = "";
    int libraryOffset;

    string? storeFilter;
    string? gogFolder;

    void PickGogFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Папка игры GOG или папка с играми GOG" };
        if (dialog.ShowDialog(this) != true) return;
        if (!GameLibrary.Local(dialog.FolderName))
            throw new InvalidOperationException("Выберите папку на локальном диске.");
        gogFolder = dialog.FolderName;
        OpenLibrary();
    }

    async void OpenLibrary()
    {
        libraryCancellation?.Cancel();
        using var cts = new CancellationTokenSource();
        libraryCancellation = cts;
        var previous = libraryScan;
        libraryScan = null;
        libraryError = null;
        libraryFilter = "";
        storeFilter = null;
        pickingExe = null;
        libraryOffset = 0;
        Navigate(9);
        try
        {
            var custom = gogFolder;
            var result = await Task.Run(() =>
            {
                var scan = GameLibrary.Scan(cts.Token);
                return custom == null ? scan : LibraryScan.Merge(scan, GogLibrary.ScanFolder(custom, cts.Token));
            }, cts.Token);
            if (!cts.IsCancellationRequested && !closed) DisplayLibrary(result, previous);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && !closed) { libraryError = ex.Message; Navigate(9); }
        }
        finally { if (libraryCancellation == cts) libraryCancellation = null; }
    }

    internal void DisplayLibrary(LibraryScan scan, LibraryScan? previous = null)
    {
        var choices = previous?.Games.ToDictionary(g => (g.Title.Store, g.Title.Id),
            g => selectedLibrary.GetValueOrDefault(g));
        libraryScan = scan;
        selectedLibrary.Clear();
        foreach (var game in scan.Games)
        {
            if (prefs.AlreadyAdded(game)) continue;
            string? path = choices != null && choices.TryGetValue((game.Title.Store, game.Title.Id), out var prior)
                ? prior : game.Suggested;
            if (path != null && game.Options.Contains(path, StringComparer.OrdinalIgnoreCase))
                selectedLibrary[game] = path;
        }
        Navigate(9);
    }

    void AddLibrarySelection(bool automate)
    {
        if (!Editable || recoveryNeeded || selectedLibrary.Count == 0 || libraryScan == null) return;
        // Keep the default shortcut independent of click order and refreshes.
        var next = prefs.WithLibraryGames(libraryScan.Games.Where(selectedLibrary.ContainsKey)
            .Select(game => (game, selectedLibrary[game])));
        if (next.Games.Count == prefs.Games.Count) return;
        if (automate)
        {
            if (!next.CanWatch() || !ApproveAutomation(next)) return;
            if (selectedLibrary.Any(p => !GameLibrary.ValidChoice(p.Key, p.Value)))
                throw new InvalidOperationException("Путь к игре изменился. Обновите список игр.");
            next.Auto = true;
        }
        Storage.Save(preferencesPath, next);
        prefs = next;
        suspended = false;
        selectedLibrary.Clear();
        libraryScan = null;
        ConfigureWatch();
        ShowGame(null);
    }

    void LibraryPage()
    {
        bool canEdit = Editable && !recoveryNeeded;
        if (libraryScan is not { } scan)
        {
            Add(Card(Row(libraryError == null ? "Ищем установленные игры…" : "Не удалось прочитать библиотеку",
                libraryError ?? "Проверяем локальные записи Steam, Epic Games и GOG. Игры не запускаются.",
                libraryError == null ? Btn("Отмена", () => ShowGame(null)) : Btn("Повторить", OpenLibrary))));
            return;
        }
        var fresh = scan.Games.Where(g => !prefs.AlreadyAdded(g)).ToArray();
        int existing = scan.Games.Length - fresh.Length;
        var refresh = Btn("Обновить", OpenLibrary);
        string info = $"Найдено игр — {scan.Games.Length}    ·    Уже добавлено — {existing}";
        var folder = Btn("Папка GOG…", PickGogFolder);
        folder.ToolTip = "Найти goggame-*.info в папке игры GOG или в её подпапках";
        string details = $"Пропущено — {scan.Ignored}    ·    Без EXE — {scan.Missing}    ·    Ошибок — {scan.Errors}";
        Add(Card(Row(info, details, Horizontal(folder, refresh), "\uE7FC"), 12));
        if (gogFolder != null) Add(Note($"Дополнительная папка GOG — {gogFolder}"));
        if (fresh.Length == 0)
        {
            Add(Card(Row("Нет новых игр в Steam, Epic Games и GOG", "В «Мои игры» можно выбрать файл запуска вручную.", Btn("Мои игры", () => ShowGame(null)))));
            return;
        }
        if (canEdit && !prefs.Common.Enabled) Add(Note("В общем профиле нет выбранных действий. Для автоматики выберите хотя бы одно действие."));
        if (!canEdit) Add(Note("Чтобы добавить игры, завершите профиль, восстановите настройки и выключите автоматику в «Мои игры»."));
        var count = LabelText("", 17, "Text", true);
        var review = LabelText("", 14, "Sub");
        var add = Btn("Добавить", () => AddLibrarySelection(false), true);
        add.ToolTip = "Сохранить игры с общим профилем без запуска и включения автоматики";
        var enable = Btn("Добавить и включить автоматику", () => AddLibrarySelection(true));
        enable.ToolTip = "Перед включением появится список игр и действий для подтверждения";
        var clear = InlineAction("Снять все", () => { selectedLibrary.Clear(); Navigate(9); });
        clear.IsEnabled = canEdit;
        void Sync()
        {
            count.Text = $"Выбрано — {selectedLibrary.Count} из {fresh.Length}";
            review.Text = $"Для проверки — {fresh.Count(g => g.Suggested == null && !selectedLibrary.ContainsKey(g))}";
            add.IsEnabled = canEdit && selectedLibrary.Count > 0;
            enable.IsEnabled = add.IsEnabled && prefs.Common.Enabled;
        }
        Sync();
        var actions = new DockPanel();
        var group = Horizontal(clear, add, enable);
        DockPanel.SetDock(group, Dock.Right);
        actions.Children.Add(group);
        var totals = new StackPanel();
        totals.Children.Add(count);
        totals.Children.Add(review);
        actions.Children.Add(totals);
        Add(GlassTile(actions, 12));

        var find = new TextBox { Text = libraryFilter, Padding = new Thickness(10,7,10,7),
            Margin = new Thickness(8,0,10,0), HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = BrushOf("Panel"), BorderBrush = BrushOf("Line"), Foreground = BrushOf("Text"), CaretBrush = BrushOf("Text"),
            ToolTip = "Название игры или часть пути" };
        bool Matches(LibraryGame g) => (storeFilter == null || g.Title.Store == storeFilter) &&
            (g.Title.Name.Contains(libraryFilter, StringComparison.OrdinalIgnoreCase) ||
            g.Options.Any(path => path.Contains(libraryFilter, StringComparison.OrdinalIgnoreCase)));
        var all = Btn("Выбрать однозначные", () =>
        {
            foreach (var game in fresh)
                if (game.Suggested != null && Matches(game)) selectedLibrary.TryAdd(game, game.Suggested);
            Navigate(9);
        });
        Button Filter(string? store)
        {
            int amount = fresh.Count(g => store == null || g.Title.Store == store);
            var button = Btn($"{store ?? "Все"}   {amount}", () =>
            {
                storeFilter = store;
                libraryOffset = 0;
                pickingExe = null;
                Navigate(9);
            }, store == storeFilter);
            button.Padding = new Thickness(10, 8, 10, 8);
            button.IsEnabled = amount != 0;
            return button;
        }
        var filters = Horizontal(Filter(null), Filter(GameTitle.Steam), Filter(GameTitle.Epic), Filter(GameTitle.Gog), LabelText("Поиск"));
        System.Windows.Automation.AutomationProperties.SetName(find, "Поиск игр");
        var tools = new DockPanel { Margin = new Thickness(0, 13, 0, 13) };
        DockPanel.SetDock(all, Dock.Right);
        tools.Children.Add(filters);
        tools.Children.Add(all);
        tools.Children.Add(find);
        Add(tools);
        var rows = new StackPanel();
        Add(rows);
        void Render()
        {
            rows.Children.Clear();
            var matches = fresh.Where(Matches).OrderBy(g => g.Suggested != null).ToArray();
            all.IsEnabled = canEdit && matches.Any(g => g.Suggested != null);
            if (libraryFilter.Length > 0 || storeFilter != null)
                rows.Children.Add(Note("Фильтры не снимают отметки. При добавлении сохранятся все выбранные игры, включая скрытые."));
            if (matches.Length == 0) { rows.Children.Add(Note("Совпадений нет.")); return; }
            const int perPage = 24;
            if (libraryOffset >= matches.Length) libraryOffset = 0;
            if (matches.Length > perPage)
            {
                var prev = Btn("←", () => { libraryOffset -= perPage; Render(); });
                var next = Btn("→", () => { libraryOffset += perPage; Render(); });
                prev.IsEnabled = libraryOffset > 0;
                next.IsEnabled = libraryOffset + perPage < matches.Length;
                var nav = Horizontal(prev, LabelText($"{libraryOffset + 1}–{Math.Min(matches.Length, libraryOffset + perPage)} из {matches.Length}"), next);
                nav.Margin = new Thickness(0,0,0,12);
                rows.Children.Add(nav);
            }
            foreach (var game in matches.Skip(libraryOffset).Take(perPage))
            {
                bool picked = selectedLibrary.TryGetValue(game, out var path);
                var current = path ?? (game.Options.Length == 1 ? game.Options[0] : game.Suggested);
                bool manual = game.Suggested == null;
                var check = Toggle(game.Title.Name, picked, on =>
                {
                    if (on && current != null) selectedLibrary[game] = current;
                    else selectedLibrary.Remove(game);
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
                var line = Row($"{game.Title.Name}   ·   {game.Title.Store}" + (manual && !picked ? "   ·   Проверить EXE" : ""), detail, control);
                var entry = new StackPanel();
                entry.Children.Add(line);
                if (pickingExe == game)
                {
                    foreach (var option in game.Options)
                    {
                        var pick = InlineAction(Path.GetRelativePath(game.Folder, option), () =>
                        {
                            selectedLibrary[game] = option;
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
        find.TextChanged += (_, _) => { libraryFilter = find.Text; libraryOffset = 0; Render(); };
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
                .Select(app => BackgroundSession.Rule + " — " + app));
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
