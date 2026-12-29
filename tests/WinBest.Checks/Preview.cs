using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinBest;

static class Preview
{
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
                prefs.Profiles[Environment.ProcessPath!] = new() { Effects = ["window"], BoostAC = true, Diagnose = true };
            }
            var fake = new MockEffects();
            var power = new TestPower { PluggedIn = true };
            var window = new MainWindow(fake, prefs, dir.FullName, power)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -6000, Top = 0, ShowActivated = false, ShowInTaskbar = false
            };
            window.ContentRendered += async (_, _) =>
            {
                if (args.Contains("--session"))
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
                    for (int i = 0; i < 11; i++)
                    {
                        if (i == 8)
                        {
                            var game = Cyberpunk.Detect() ?? Path.Combine(dir.FullName, "Cyberpunk2077.exe");
                            prefs.Games.Add(game);
                            prefs.Profiles[game] = new GameProfile { Smooth = true };
                            window.editingGame = game;
                        }
                        if (i == 9) { window.Navigate(7); await window.Record(3); }
                        if (i == 10 && window.editingGame is string current)
                            window.driverView = (current, new DriverProfile("Cyberpunk 2077",2,new(5,false),new(0,false)));
                        window.Navigate(i is 8 or 10 ? 2 : i == 9 ? 7 : i);
                        if (i == 10) window.Scroll.ScrollToVerticalOffset(660);
                        await Task.Delay(i is 0 or 3 ? 2300 : 220);
                        var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        image.Render(window);
                        var file = new PngBitmapEncoder();
                        file.Frames.Add(BitmapFrame.Create(image));
                        using var stream = File.Create($"artifacts/page-{i}.png");
                        file.Save(stream);
                    }
                }
                window.Close();
                dir.Delete();
            };
            app.Run(window);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
    }
}



