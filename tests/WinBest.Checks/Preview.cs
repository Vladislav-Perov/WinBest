using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinBest;

static class Preview
{
    static void CheckSteamImport(MainWindow window, string folder)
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
        string path = Path.Combine(folder, "DemoGame.exe");
        string file = Path.Combine(folder, "preferences.json");
        File.WriteAllBytes(path, []);
        var demo = new SteamGame(new(123, "Demo"), folder, [path, Path.Combine(folder, "Other.exe")], null);
        window.DisplaySteam(new SteamScan(1, 0, 0, 0, [demo]));
        Click(window.Page, "Выбрать EXE");
        Click(window.Page, "DemoGame.exe");
        void Submit(string answer)
        {
            bool reviewed = false;
            window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                var dialog = window.OwnedWindows.Cast<Window>().Single();
                reviewed = Descendants(dialog).OfType<TextBlock>().Any(label =>
                    label.Text.Contains(path) && label.Text.Contains(Effect.All.First().Title));
                Click(dialog, answer);
            });
            Click(window.Page, "Добавить и включить автоматику");
            if (!reviewed) throw new Exception("Missing Steam approval summary");
        }
        Submit("Отмена");
        if (File.Exists(file) || window.HomeGame != null) throw new Exception("Cancellation changed Steam rules");
        Console.WriteLine("OK  Cancelling Steam approval leaves the library and preferences unchanged");
        Submit("Разрешить автоматику");
        if (Preferences.Load(file) is not { Auto: true, Games.Count: 1 } || window.HomeGame != path)
            throw new Exception("Steam approval did not persist selected EXE");
        Console.WriteLine("OK  Manual EXE choice and Steam approval persist the reviewed game");
        File.Delete(path);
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
                if (args.Contains("--steam-ui")) CheckSteamImport(window, dir.FullName);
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
                    for (int i = 0; i < 18; i++)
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
                            SteamGame Demo(uint id, string name, params string[] paths)
                            {
                                string folder = Path.Combine(@"D:\SteamLibrary\steamapps\common", name);
                                var options = paths.Select(p => Path.Combine(folder, p)).ToArray();
                                return new(new(id, name), folder, options, paths.Length == 1 ? options[0] : null);
                            }
                            window.DisplaySteam(new SteamScan(2, 1, 0, 0,
                            [
                                Demo(11, "Night Circuit", "NightCircuit.exe", @"Binaries\Win64\NightCircuit-Win64-Shipping.exe"),
                                Demo(12, "Alpine Trails", "AlpineTrails.exe"),
                                Demo(13, "Copper Skies", "CopperSkies.exe"),
                                Demo(14, "Far Orbit", @"bin\FarOrbit.exe"),
                                Demo(15, "Grand Rally", "Rally.exe"),
                                Demo(16, "Tidal Drift", "TidalDrift.exe")
                            ]));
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
