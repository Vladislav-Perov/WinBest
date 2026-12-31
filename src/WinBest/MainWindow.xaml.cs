using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace WinBest;

public partial class MainWindow : Window
{
    readonly PcMonitor monitor = new();
    readonly IEffects effects;
    readonly Profile profile, baseline, powerBaseline;
    bool recoveryNeeded;
    Preferences prefs;
    readonly GameWatch watch = new();
    readonly DispatcherTimer stats = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer games = new() { Interval = TimeSpan.FromSeconds(4) };
    bool active, locked, closed, checking, suspended;
    int page, revision;
    string? playing;
    Action<Sample>? update;
    readonly List<double> cpuHistory = [], ramHistory = [];
    static readonly string[] Titles = ["Главная", "Общий профиль", "Мои игры", "Процессы", "Приложения", "Сравнение FPS", "Настройки Windows", "Диагностика", "Разовая настройка", "Поиск игр"];

    public MainWindow() : this(new WindowsEffects(), PreferencesForStart(), Storage.Folder) { }

    static Preferences PreferencesForStart()
    {
        try { return Preferences.Load(); }
        catch (Exception ex) { MessageBox.Show("Не удалось прочитать профиль. Выбраны исходные значения.\n" + ex.Message, "WinBest"); return new(); }
    }

    readonly string preferencesPath;
    internal MainWindow(IEffects backend, Preferences settings, string folder, IPowerMode? testPower = null)
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 12);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 12);
        effects = backend;
        prefs = settings;
        preferencesPath = Path.Combine(folder, "preferences.json");
        LoadHistory();
        tuning = new DriverTuning(nvidia, Path.Combine(folder, "nvidia.json"));
        profile = new Profile(effects, Path.Combine(folder, "session.json"), testPower);
        SetupShell();
        baseline = new Profile(effects, Path.Combine(folder, "baseline.json"), testPower, allowPriorities: false);
        powerBaseline = new Profile(effects, Path.Combine(folder, "baseline-power.json"), testPower, allowPriorities: false, powerOnly: true);
        CheckBaseline();
        StateChanged += (_, _) => {
            Max.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            Padding = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            Telemetry();
        };
        Closing += OnClose;
        stats.Tick += (_, _) => ReadStats();
        games.Tick += (_, _) => CheckGames();
        backgroundTimer.Tick += (_, _) => SampleWindows();
        focusTimer.Tick += (_, _) => CheckBackgroundFocus();
        Loaded += (_, _) => { Navigate(recoveryNeeded ? 8 : 0); ConfigureWatch(); };
    }

    void Minimize(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Exit(object s, RoutedEventArgs e) => Close();
    void Retry(object s, RoutedEventArgs e) { if (Pending) Stop(); else Navigate(8); }
    bool Pending => !active && profile.Exists;
    bool Auto => !recoveryNeeded && prefs.Auto && !suspended && prefs.CanWatch();
    bool Confirm(string message, string title) => MessageBox.Show(this, message, title, MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    void Error(Exception ex) => MessageBox.Show(this, ex.Message, "WinBest", MessageBoxButton.OK, MessageBoxImage.Warning);
    void Save()
    {
        revision++;
        try { Storage.Save(preferencesPath, prefs); }
        catch (Exception ex) { prefs.Auto = false; games.Stop(); Error(ex); }
    }

    void ConfigureWatch()
    {
        revision++;
        if (Auto && (!active || watch.OwnsSession) && !Pending && !closed) games.Start(); else games.Stop();
    }
    async void CheckGames()
    {
        if (checking || locked || !Auto || Pending || (active && !watch.OwnsSession)) return;
        checking = true;
        int version = revision;
        var paths = prefs.Watched();
        try
        {
            string? found = await Task.Run(() => GameWatch.Find(paths));
            if (version != revision || locked || closed || !Auto || Pending) return;
            var decision = watch.Tick(found != null, active, DateTimeOffset.UtcNow);
            if (decision == Decision.Start) Start(true, found);
            else if (decision == Decision.Restore) Stop(true);
            else UpdateStatus();
        }
        catch (Exception ex) { suspended = true; ConfigureWatch(); Error(ex); Navigate(page); }
        finally { checking = false; }
    }

    void Start(bool automatic, string? game = null)
    {
        if (locked || active || Pending || recoveryNeeded) return;
        locked = true;
        revision++;
        try
        {
            var selection = prefs.For(game);
            var plan = profile.Plan(selection.Effects, selection.BoostAC);
            var candidates = Candidates(game);
            bool diagnose = selection.Diagnose && captureCancellation == null;
            if (plan.Empty && !automatic && candidates.Length == 0 && !diagnose)
            {
                MessageBox.Show(this, "Изменений нет. Выбранные параметры уже действуют или недоступны. Проверьте общий профиль и питание.", "WinBest");
                return;
            }
            if (!automatic && !Confirm("До остановки профиля или выхода из WinBest\n\n" +
                plan.Description + (diagnose ? "\n• Запись нагрузки до 10 минут" : "") + string.Concat(candidates.Select(p => "\n• " + BackgroundSession.Rule + " — " + p)) +
                "\n\nИсходные значения будут сохранены. Продолжить?", "Включить игровой профиль?")) return;
            if (!plan.Empty) profile.Apply(plan);
            playing = game;
            active = true;
            if (automatic) watch.Started();
            if (diagnose && captureCancellation == null)
            {
                diagnosticGame = game;
                _ = Record(600, true);
            }
        }
        catch (Exception ex) { suspended = true; Error(ex); }
        finally { locked = false; ConfigureWatch(); WatchBackground(); Navigate(page); }
    }

    void Stop(bool automatic = false)
    {
        if (locked) return;
        locked = true;
        revision++;
        try
        {
            if (!automatic && (watch.OwnsSession || Pending)) { prefs.Auto = false; Save(); }
            profile.Restore();
        }
        catch (Exception ex) { suspended = true; Error(ex); }
        finally
        {
            if (recordingWithProfile) captureCancellation?.Cancel();
            watch.Reset(); active = false; playing = null; locked = false;
            WatchBackground();
            ConfigureWatch(); Navigate(page);
        }
    }

    void OnClose(object? sender, CancelEventArgs args)
    {
        if (locked) { args.Cancel = true; return; }
        locked = true;
        revision++;
        try { if (active) profile.Restore(); }
        catch (Exception ex)
        {
            if (!Confirm(ex.Message + "\nЗакрыть WinBest и повторить восстановление при новом запуске?", "Восстановление не завершено"))
            { args.Cancel = true; locked = false; return; }
        }
        closed = true; focusTimer.Stop(); pickerCancellation?.Cancel(); libraryCancellation?.Cancel(); stats.Stop(); games.Stop(); backgroundTimer.Stop(); captureCancellation?.Cancel();
    }

    void UpdateStatus()
    {
        Status.Text = Pending ? "Требуется восстановление" : active
            ? (playing != null ? $"Профиль  ·  {GameName(playing)}" : "Профиль включён вручную")
            : suspended ? "Автоматика приостановлена" : Auto ? "Ожидание игры" : "Обычный режим";
        Status.ToolTip = Status.Text;
        StatusDot.Fill = BrushOf(Pending || suspended ? "Accent" : "Green");
        BannerMessage.Text = Pending ? "Верните предыдущие значения перед новой сессией." :
            "Разовая настройка прервана. Проверьте снимок перед запуском профилей.";
        Banner.Visibility = Pending || recoveryNeeded ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void Navigate(int index)
    {
        bool changed = page != index;
        if (page == 9 && changed)
        {
            libraryCancellation?.Cancel();
            selectedLibrary.Clear();
            libraryScan = null;
            pickingExe = null;
        }
        pickerCancellation?.Cancel();
        backgroundHeading = null;
        refreshBackground = null;
        page = index;
        update = null;
        Page.Children.Clear();
        RefreshShell(index);
        try
        {
            switch (index)
            {
                case 0: Dashboard(); break;
                case 1: ProfilePage(); break;
                case 2: GamesPage(); break;
                case 3: TasksPage(); break;
                case 4: AppsPage(); break;
                case 5: BenchPage(); break;
                case 6: SettingsPage(); break;
                case 7: DiagnosticsPage(); break;
                case 8: BaselinePage(); break;
                case 9: LibraryPage(); break;
            }
        }
        catch (Exception ex) { Add(Note("Не удалось открыть раздел. " + ex.Message)); }
        if (changed) Scroll.ScrollToTop();
        Telemetry();
    }

    void Telemetry()
    {
        if (WindowState != WindowState.Minimized && page is 0 or 3 && update != null)
        { ReadStats(); stats.Start(); }
        else stats.Stop();
    }
    void ReadStats()
    {
        var s = monitor.Read();
        if (page == 3 && s.Cpu.HasValue) cpuHistory.Add(s.Cpu.Value);
        if (page == 3) ramHistory.Add(s.Ram);
        if (cpuHistory.Count > 45) cpuHistory.RemoveAt(0);
        if (ramHistory.Count > 45) ramHistory.RemoveAt(0);
        PowerLabel.Text = s.Power.Split('·')[0].Trim();
        PowerLabel.ToolTip = s.Power;
        update?.Invoke(s);
    }
}
