using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinBest;

static class Preview
{
    static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var item in Descendants(child)) yield return item;
        }
    }
    static void Click(DependencyObject root, string caption)
    {
        var button = Descendants(root).OfType<Button>().Single(b => Equals(b.Content, caption));
        if (!button.IsEnabled) throw new Exception($"Disabled button {caption}");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static void CheckLibraryImport(MainWindow window, string folder)
    {
        string path = Path.Combine(folder, "DemoGame.exe");
        string file = Path.Combine(folder, "preferences.json");
        File.WriteAllBytes(path, []);
        var demo = new LibraryGame(new(GameTitle.Epic, "123", "Demo"), folder, [path, Path.Combine(folder, "Other.exe")], null);
        string gogPath = Path.Combine(folder, "Second.exe");
        File.WriteAllBytes(gogPath, []);
        var gog = new LibraryGame(new(GameTitle.Gog, "123", "Second"), folder, [gogPath], gogPath);
        var scan = new LibraryScan(2, 0, 0, 0, [demo, gog]);
        window.DisplayLibrary(scan);
        Click(window.Page, "Epic Games   1");
        if (Descendants(window.Page).OfType<TextBlock>().Any(label => label.Text.Contains(gogPath)))
            throw new Exception("Store filter did not hide GOG game");
        Click(window.Page, "Выбрать EXE");
        Click(window.Page, "DemoGame.exe");
        window.DisplayLibrary(scan with { Games = [demo with { Options = [.. demo.Options] }, gog] }, scan);
        void Submit(string answer)
        {
            bool reviewed = false;
            window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                var dialog = window.OwnedWindows.Cast<Window>().Single();
                reviewed = Descendants(dialog).OfType<TextBlock>().Any(label =>
                    label.Text.Contains(path) && label.Text.Contains(gogPath) && label.Text.Contains(Effect.All.First().Title));
                Click(dialog, answer);
            });
            Click(window.Page, "Добавить и включить автоматику");
            if (!reviewed) throw new Exception("Missing cross-store approval summary");
        }
        Submit("Отмена");
        if (File.Exists(file) || window.HomeGame != null) throw new Exception("Cancellation changed library rules");
        Console.WriteLine("OK  Cancelling cross-store approval leaves the library and preferences unchanged");
        Submit("Разрешить автоматику");
        var saved = Preferences.Load(file);
        if (!saved.Auto || !saved.Games.SequenceEqual([path, gogPath]) || window.HomeGame != path ||
            saved.Library[path].Store != GameTitle.Epic || saved.Library[gogPath].Store != GameTitle.Gog)
            throw new Exception("cross-store approval did not persist selected EXE");
        Console.WriteLine("OK  Manual EXE choice and cross-store approval persist the reviewed game");
        File.Delete(path);
        File.Delete(gogPath);
        File.Delete(file);
    }

    internal static void Run(string[] args)
    {
        Thread thread = new(() =>
        {
            var app = new App();
            app.InitializeComponent();
            var dir = Directory.CreateTempSubdirectory("WinBest-UI-");
            var prefs = new Preferences();
            if (args.Contains("--auto"))
            {
                prefs.Auto = true;
                prefs.Games = Enumerable.Range(1,5).Select(i => Path.Combine(dir.FullName, $"WinBestDemo{i}.exe")).ToList();
            }
            if (args.Contains("--session"))
            {
                prefs.Auto = true; prefs.Games = [Environment.ProcessPath!];
                prefs.Common = new() { Effects = ["window"], BoostAC = true, Diagnose = true };
            }
            var fake = new MockEffects();
            var power = new TestPower { PluggedIn = true };
            var window = new MainWindow(fake, prefs, dir.FullName, power)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -6000, Top = 0, ShowActivated = false, ShowInTaskbar = false
            };
            window.ContentRendered += async (_, _) =>
            {
                if (args.Contains("--steam-ui") || args.Contains("--library-ui")) CheckLibraryImport(window, dir.FullName);
                else if (args.Contains("--session"))
                {
                    var path = Path.Combine(dir.FullName, "session.json");
                    for (int i = 0; i < 80 && !File.Exists(path); i++) await Task.Delay(100);
                    if (!File.Exists(path) || fake.State["window"] || !fake.State["menu"] || power.Value != PowerMode.Performance) throw new Exception("Session did not start");
                    Console.WriteLine("OK  Background detector applied fake effects");
                    prefs.Games = [Path.Combine(dir.FullName, "MissingGame.exe")];
                    for (int i = 0; i < 230 && File.Exists(path); i++) await Task.Delay(100);
                    if (File.Exists(path) || fake.State.Values.Any(v => !v) || power.Value != Guid.Empty) throw new Exception("Session did not end");
                    for (int i = 0; i < 50 && window.report == null; i++) await Task.Delay(100);
                    if (window.report?.Points.Length is not > 0) throw new Exception("No automatic telemetry");
                    Console.WriteLine("OK  Session started and stopped automatic telemetry");
                    Console.WriteLine("OK  Real timer restored fake effects after grace period");
                }
                else if (args.Contains("--measure"))
                {
                    await Task.Delay(4200);
                    using var p = Process.GetCurrentProcess();
                    void Memory(string name)
                    {
                        p.Refresh();
                        Console.WriteLine($"{name} private {p.PrivateMemorySize64 / 1048576d:F1} MiB   working set {p.WorkingSet64 / 1048576d:F1} MiB");
                    }
                    Memory("Open");
                    window.WindowState = WindowState.Minimized;
                    await Task.Delay(4000);
                    Memory("Minimized");
                    var start = p.TotalProcessorTime;
                    var ts = Stopwatch.StartNew();
                    await Task.Delay(60000);
                    Memory("After 60s");
                    var cpu = p.TotalProcessorTime - start;
                    Console.WriteLine($"CPU {cpu.TotalMilliseconds:F3} ms  {cpu / ts.Elapsed * 100 / Environment.ProcessorCount:F4}%  {Environment.ProcessorCount} threads");
                }
                else
                {
                    Directory.CreateDirectory("artifacts");
                    for (int i = 0; i < 24; i++)
                    {
                        if (i == 8)
                        {
                            var game = Cyberpunk.Detect() ?? Path.Combine(dir.FullName, "Cyberpunk2077.exe");
                            prefs.Games.Add(game);
                            var profile = prefs.For(game);
                            profile.Smooth = true;
                            prefs.SetException(game, profile, nameof(profile.Smooth));
                            window.editingGame = game;
                        }
                        if (i == 9) { window.Navigate(7); await window.Record(3); }
                        if (i == 10 && window.editingGame is string current)
                            window.driverView = (current, new DriverProfile("Cyberpunk 2077",2,new(5,false),new(0,false)));
                        if (i == 12)
                        {
                            var csv = Path.Combine(dir.FullName, "frames.csv");
                            File.WriteAllLines(csv, new[] { "Frame time (ms)" }.Concat(Enumerable.Range(0, 3000)
                                .Select(n => n is 440 or 951 or 1540 or 2640 ? "72" : (16 + n % 5).ToString())));
                            window.linkedRun = Benchmark.Read(csv);
                            File.Delete(csv);
                        }
                        if (i == 13) { window.Width = 860; window.Height = 540; }
                        if (i == 15)
                        {
                            window.Width = 1280;
                            window.Height = 820;
                            var oneTime = new Profile(fake, Path.Combine(dir.FullName, "baseline.json"), power, allowPriorities: false);
                            oneTime.Apply(oneTime.Plan(Effect.All.Select(e => e.Id), false));
                        }
                        if (i is 16 or 17)
                        {
                            window.Width = i == 16 ? 1280 : 860;
                            window.Height = i == 16 ? 820 : 540;
                            LibraryGame Demo(uint id, string name, params string[] paths)
                            {
                                string store = id switch { 11 or 13 => GameTitle.Epic, 12 or 16 => GameTitle.Gog, _ => GameTitle.Steam };
                                string folder = Path.Combine(@"D:\Games", store, name);
                                var options = paths.Select(p => Path.Combine(folder, p)).ToArray();
                                return new(new(store, id.ToString(), name), folder, options, paths.Length == 1 ? options[0] : null);
                            }
                            window.DisplayLibrary(new LibraryScan(2, 1, 0, 0,
                            [
                                Demo(11, "Night Circuit", "NightCircuit.exe", @"Binaries\Win64\NightCircuit-Win64-Shipping.exe"),
                                Demo(12, "Alpine Trails", "AlpineTrails.exe"),
                                Demo(13, "Copper Skies", "CopperSkies.exe"),
                                Demo(14, "Far Orbit", @"bin\FarOrbit.exe"),
                                Demo(15, "Grand Rally", "Rally.exe"),
                                Demo(16, "Tidal Drift", "TidalDrift.exe")
                            ]));
                        }
                        else if (i is 22 or 23)
                        {
                            window.Width = i == 22 ? 1280 : 860;
                            window.Height = i == 22 ? 820 : 540;
                            if (i == 22) HistoryChecks.Demo(window.history);
                            window.Navigate(5);
                            if (i == 22) Click(window.Page, "Сравнить серию");
                            if (!Descendants(window.Page).OfType<TextBlock>().Any(label => label.Text.Contains("Δ") && label.Text.Contains("P99")))
                                throw new Exception("Missing series");
                            Console.WriteLine("OK  Six-run series visible");
                        }
                        else if (i is 20 or 21)
                        {
                            window.Width = i == 20 ? 1280 : 860;
                            window.Height = i == 20 ? 820 : 540;
                            window.report = ResourceChecks.Demo();
                            window.linkedRun = ResourceChecks.RunFor(window.report);
                            window.Navigate(7);
                            Click(window.Page, "Выбрать игру");
                            Click(window.Page, "Вся система");
                            Click(window.Page, "Выбрать игру");
                            Click(window.Page, "Cyberpunk 2077");
                            Click(window.Page, "2 мин");
                            Console.WriteLine("OK  Direct recording controls with linked resource report");
                        }
                        else if (i is 18 or 19)
                        {
                            window.Width = i == 18 ? 1280 : 860;
                            window.Height = i == 18 ? 820 : 540;
                            window.Navigate(3);
                            if (i == 18)
                            {
                                Click(window.Page, "GPU");
                                Click(window.Page, "Диск");
                                Console.WriteLine("OK  GPU and disk sorting");
                            }
                            Click(window.Page, "Настроить фон");
                            await Task.Delay(180);
                            var heading = Descendants(window.Page).OfType<TextBlock>().Single(t => t.Text == "Фоновые приложения");
                            double position = heading.TranslatePoint(new Point(), window.Scroll).Y;
                            if (position < 0 || position > 120) throw new Exception($"Background shortcut at {position}");
                            Console.WriteLine("OK  Process list opens background rules directly");
                            var panel = window.Page.Children.OfType<StackPanel>().Single(c => c.Children.Count == 0);
                            window.RenderBackgroundChoices(panel,
                            [
                                new(@"D:\Apps\Video Editor\Editor.exe", 7.3, 965 * 1048576L, true, 6.2),
                                new(@"D:\Apps\Browser\Browser.exe", 3.8, 518 * 1048576L, true, null),
                                new(@"D:\Apps\Notes\Notes.exe", .4, 115 * 1048576L, false, null)
                            ], prefs.For(null), () => throw new Exception("Preview must not commit rules"));
                            var first = ((DockPanel)((Border)panel.Children[1]).Child).Children.OfType<CheckBox>().Single();
                            if (first.IsChecked != false) throw new Exception("Preselected a background rule");
                            first.IsChecked = true;
                            first.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                            var apply = ((DockPanel)((Border)panel.Children[^1]).Child).Children.OfType<Button>().Single();
                            if (!apply.IsEnabled || prefs.Common.BackgroundApps.Count > 0) throw new Exception("Selection changed preferences");
                            window.UpdateLayout();
                            window.Scroll.ScrollToVerticalOffset(panel.TranslatePoint(new Point(), window.Page).Y - 193);
                            Console.WriteLine("OK  Background picker requires explicit selection and confirmation");
                        }
                        else window.Navigate(i switch { 8 or 10 => 2, 9 => 7, 11 or 14 or 15 => 8, 12 or 13 => 0, _ => i });
                        if (i == 10) window.Scroll.ScrollToVerticalOffset(660);
                        await Task.Delay(i is 0 or 3 ? 2300 : 220);
                        if (window.Page.Children.OfType<System.Windows.Controls.TextBlock>().Any(label => label.Text.StartsWith("Не удалось открыть раздел")))
                            throw new Exception($"Page {i} did not render");
                        var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        image.Render(window);
                        var file = new PngBitmapEncoder();
                        file.Frames.Add(BitmapFrame.Create(image));
                        using var stream = File.Create($"artifacts/page-{i}.png");
                        file.Save(stream);
                    }
                }
                window.Close();
                if (File.Exists(Path.Combine(dir.FullName, "baseline.json")))
                {
                    if (fake.State.Values.Any(on => on)) throw new Exception("Baseline reverted on close");
                    new Profile(fake, Path.Combine(dir.FullName, "baseline.json"), power, allowPriorities: false).Restore();
                    Console.WriteLine("OK  Closing the window preserves one-time settings");
                }
                dir.Delete();
            };
            app.Run(window);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
    }
}
