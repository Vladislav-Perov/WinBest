using WinBest;
using System.IO;
using System.Diagnostics;

if (args is ["--cyberpunk", var gamePath])
{
    await CyberpunkTrial.Record(gamePath);
    return;
}

if (args.Contains("--replay"))
{
    var replayed = await AutoFrames.Collect(1268, "dwm.exe", 10, false, default, () => { }, args[^1]);
    Check(replayed.Runs is [{ Count: 199, FirstCounter: > 0, ProcessId: 1268, Skipped: 0 }],
        "PresentMon 2.6.1 ETL replay via private pipe, PID, QPC and all 199 frames");
    return;
}

if (args.Contains("--resources"))
{
    if (AutoFrames.Installed)
    {
        var probe = await AutoFrames.Collect(Environment.ProcessId, Environment.ProcessPath!, 1, false, default, () => { });
        Console.WriteLine($"Live PresentMon probe: {probe.Message ?? "OK"}");
    }
    using var device = new DeviceCounters();
    var disk = new DiskCounters();
    var before = disk.Read();
    var key = before?.Keys.FirstOrDefault(k => k.Item1 == Environment.ProcessId);
    using var file = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
        FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough | FileOptions.DeleteOnClose);
    file.Write(new byte[4 * 1024 * 1024]);
    file.Flush(true);
    await Task.Delay(1050);
    var after = disk.Read();
    var sample = device.Sample();
    Console.WriteLine($"Disk records {before?.Count}, GPU active {sample.Engines?.Count}, latency {sample.DiskMs:F3} ms");
    if (key is { Item1: > 0 } id && after != null)
        Check(after[id].Written - before![id].Written >= 4 * 1024 * 1024, "Write-through disk counters track a temporary file");
    Console.WriteLine($"Logical processors {device.Cores.Count} of {Environment.ProcessorCount}");
    if (device.Cores.Count > 0) Check(device.Cores.All(p => p.Value is >= 0 and <= 100), "Per-processor counters");
    if (sample.Engines != null)
        Check(sample.Engines.All(e => e.Percent is > 0 and <= 100), "GPU Engine instances are valid");
    using var self = Process.GetCurrentProcess();
    var initialCpu = self.TotalProcessorTime;
    var elapsed = Stopwatch.StartNew();
    var live = await Capture.Run("probe", false, 10, null, default);
    self.Refresh();
    var cost = (self.TotalProcessorTime - initialCpu).TotalSeconds / elapsed.Elapsed.TotalSeconds / Environment.ProcessorCount;
    var readings = live.Points.Select(p => p.Activity).OfType<ProcessActivity>().ToArray();
    Console.WriteLine($"Samples {readings.Length}, CPU {cost:P3}, GPU {readings.Count(a => a.HasGpu)}, disk {readings.Count(a => a.HasDisk)}, rows {readings.Sum(a => a.Rows.Length)}");
    Check(readings.Length >= 8, "Sustained resource capture");
    if (key is { Item1: > 0 } && after != null)
        Check(readings.Any(a => a.HasDisk), "Disk counters match PID and process creation time");
    return;
}

if (args.Contains("--test-window"))
{
    var child = new Thread(() =>
    {
        var w = new System.Windows.Window { Title = "WinBest priority test", Left = -5000, Top = 0, ShowActivated = false, Width = 100, Height = 100 };
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(35) };
        timer.Tick += (_,_) => w.Close();
        timer.Start();
        new System.Windows.Application().Run(w);
    });
    child.SetApartmentState(ApartmentState.STA);
    child.Start(); child.Join();
    return;
}

if (args.Contains("--priority"))
{
    var helperExe = Path.Combine(AppContext.BaseDirectory, "WinBest.TestWindow.exe");
    File.Copy(Environment.ProcessPath!, helperExe);
    try
    {
        using var helper = Process.Start(new ProcessStartInfo(helperExe, "--test-window")
            { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden })!;
        try
        {
            for (int i = 0; i < 50 && helper.MainWindowHandle == 0; i++) { Thread.Sleep(100); helper.Refresh(); }
            await Task.Delay(1000);
            helper.Refresh();
            if (helper.MainWindowHandle == 0) throw new Exception("Test window did not start");
            helper.PriorityClass = ProcessPriorityClass.Normal;
            var target = BackgroundPolicy.Scan([helperExe]).Single(x => x.Target.Pid == helper.Id).Target;
            var measured = await BackgroundPicker.Measure([], null, default);
            Check(measured.Any(row => row.Path.Equals(helperExe, StringComparison.OrdinalIgnoreCase)),
                "Real six-second picker discovers the owned window");
            var policy = new BackgroundPolicy();
            Check(policy.Lower(target), "Test process accepted a change"); helper.Refresh();
            Check(helper.PriorityClass == ProcessPriorityClass.BelowNormal, "Real priority change on owned test window");
            Check(BackgroundPolicy.Scan([helperExe]).Any(row => row.Target == target && row.Priority == ProcessPriorityClass.BelowNormal),
                "Lowered window remains visible to next CPU sample");
            Check(!policy.Lower(target), "Never claim an already reduced priority");
            policy.Restore(target); helper.Refresh();
            Check(helper.PriorityClass == ProcessPriorityClass.Normal, "Real priority rollback on owned test window");
        }
        finally { if (!helper.HasExited) { helper.Refresh(); helper.CloseMainWindow(); helper.WaitForExit(38000); } }
    }
    finally { File.Delete(helperExe); }
    return;
}

if (args.Contains("--steam") || args.Contains("--library"))
{
    var timer = Stopwatch.StartNew();
    var scan = args.Contains("--library") ? GameLibrary.Scan(default) : SteamLibrary.Scan(SteamLibrary.Locate());
    Console.WriteLine($"Libraries {scan.Libraries}   Games {scan.Games.Length}   Ignored {scan.Ignored}   Missing {scan.Missing}   Errors {scan.Errors}   {timer.ElapsedMilliseconds} ms");
    foreach (var item in scan.Games)
        Console.WriteLine($"{item.Title.Store} {item.Title.Id}  {item.Title.Name}  →  {Path.GetFileName(item.Suggested) ?? "?"}  ({string.Join(", ", item.Options.Select(Path.GetFileName))})");
    return;
}

if (args.Contains("--nvidia-read"))
{
    Console.WriteLine(new NvidiaDriver().Read("Cyberpunk2077.exe"));
    return;
}

static void Check(bool success, string title)
{
    if (!success) throw new Exception(title);
    Console.WriteLine("OK  " + title);
}
static bool Throws(Action task)
{
    try { task(); return false; }
    catch (Exception) { return true; }
}

if (args.Contains("--session") || args.Contains("--screens") || args.Contains("--measure") || args.Contains("--steam-ui") || args.Contains("--library-ui")) { Preview.Run(args); return; }
var dir = Directory.CreateTempSubdirectory("WinBest-");
OptimizationChecks.Run(dir.FullName, Check);
SharedProfileChecks.Run(dir.FullName, Check);
SteamChecks.Run(dir.FullName, Check);
StoreChecks.Run(dir.FullName, Check);
ResourceChecks.Run(dir.FullName, Check);
HistoryChecks.Run(dir.FullName, Check);
var path = Path.Combine(dir.FullName, "backup.json");
var watch = new GameWatch();
var now = DateTimeOffset.UtcNow;
Check(watch.Tick(true, true, now) == Decision.None && watch.Tick(false, true, now.AddMinutes(2)) == Decision.None, "Manual profile stays manual");
Check(watch.Tick(true, false, now) == Decision.Start, "Start on detection");
watch.Started();
Check(watch.Tick(false, true, now) == Decision.None && watch.Tick(false, true, now.AddSeconds(11)) == Decision.None, "Grace period");
Check(watch.Tick(true, true, now.AddSeconds(12)) == Decision.None && watch.Tick(false, true, now.AddSeconds(20)) == Decision.None && watch.Tick(false, true, now.AddSeconds(32)) == Decision.Restore, "Reset grace when second game opens");
Check(GameWatch.Find([Environment.ProcessPath!]) != null && GameWatch.Find([Path.Combine(dir.FullName, Path.GetFileName(Environment.ProcessPath!))]) == null, "Exact executable path");
var fake = new MockEffects();
var p = new Profile(fake, path);
var ids = Effect.All.Select(e => e.Id).ToArray();
fake.State[ids[0]] = false;
var plan = p.Preview(ids);
Check(plan.Length == ids.Length - 1, "Skip already disabled");
p.Apply(plan);
Check(p.Load().Completed && fake.State.Values.All(v => !v), "Apply and persist snapshot");
Check(Throws(() => p.Apply(plan)), "Cannot overwrite snapshot");
new Profile(fake, path).Restore();
Check(!p.Exists && !fake.State[ids[0]] && p.Preview(ids).SequenceEqual(plan), "Recovery after restart");
fake.FailOff = ids[2];
Check(Throws(() => p.Apply(plan)) && !p.Exists && fake.State[ids[1]], "Rollback on Windows refusal");
fake.FailOn = ids[1];
Check(Throws(() => p.Apply(plan)) && p.Exists && !p.Load().Completed, "Preserve failed rollback");
fake.FailOn = null;
p.Restore();
Check(!p.Exists && fake.State[ids[1]], "Retry rollback");
File.WriteAllText(path, "{}");
Check(Throws(p.Restore) && p.Exists, "Retain invalid journal");
File.Delete(path);
File.WriteAllLines(path, new[] {"Application,ProcessID,MsBetweenPresents"}.Concat(Enumerable.Repeat("game,3,10", 99)).Append("game,3,100").Append("game,3,NA"));
var stats = Benchmark.Read(path);
Check(stats.Low == 10 && stats.P99 == 10 && stats.Hitches == 1 && stats.Skipped == 1 && Math.Abs(stats.Average - 100000d / 1090) < .001, "PresentMon statistics");
File.AppendAllLines(path, Enumerable.Repeat("game,4,10", 100));
Check(Throws(() => Benchmark.Read(path)), "Reject mixed processes");
var streams = Benchmark.ReadStreams(path);
Check(streams.Length == 2 && streams[1].Average == 100 && streams[0].Trace.Max() == 100, "Stream selection and peak graph");
var run = dir.CreateSubdirectory("Benchmark_Test");
var nativeFile = Path.Combine(run.FullName, "frames.csv");
File.WriteAllLines(nativeFile, new[] { "Frame;Frame time (ms)" }.Concat(Enumerable.Repeat("1;16,5", 9990)).Concat(Enumerable.Repeat("1;100", 10)));
var native = Benchmark.Read(Cyberpunk.Runs(dir.FullName).Single());
Check(native.LowPointOne == 10 && native.Hitches == 10 && native.Slow == 10 && !native.Comparable(stats), "Cyberpunk frames and 0.1% low");
File.Delete(nativeFile);
run.Delete();
File.WriteAllText(path, """{"Games":["A:\\Test.exe"],"Effects":["client"],"Auto":true}""");
var old = Preferences.Load(path);
Check(old.Auto && !old.For(old.Games[0]).BoostAC && old.For(old.Games[0]).Effects.Single() == "client", "0.1 preferences migration");
old.Profiles[old.Games[0]] = new() { BoostAC = true, Smooth = true };
Storage.Save(path, old);
Check(Preferences.Load(path).For(@"a:\test.exe").BoostAC, "Individual profile roundtrip");
File.Delete(path);
var ac = new TestPower();
var powerProfile = new Profile(fake, path, ac);
Check(powerProfile.Plan([], true).Empty, "Do not switch AC mode on battery");
ac.PluggedIn = true;
powerProfile.Apply(powerProfile.Plan([], true));
Check(ac.Value == PowerMode.Performance && powerProfile.Load().PreviousAC == Guid.Empty, "Power-only snapshot");
new Profile(fake, path, ac).Restore();
Check(ac.Value == Guid.Empty && !powerProfile.Exists, "Power mode rollback after restart");
powerProfile.Apply(powerProfile.Plan([], true));
ac.Value = PowerMode.Economy;
powerProfile.Restore();
Check(ac.Value == PowerMode.Economy, "Preserve external changes");
fake.FailOff = null;
ac.Fail = true;
Check(Throws(() => powerProfile.Apply(powerProfile.Plan([ids[1]], true))) && fake.State[ids[1]] && !powerProfile.Exists, "Power failure rolls back effects");
ac.Fail = false;
powerProfile.Apply(powerProfile.Plan([ids[1]], true));
ac.Fail = true;
Check(Throws(powerProfile.Restore) && fake.State[ids[1]] && powerProfile.Exists, "Restore effects despite power error");
ac.Fail = false;
powerProfile.Restore();
File.WriteAllText(path, """{"Disabled":["client"],"Completed":true}""");
fake.State["client"] = false;
powerProfile.Restore();
Check(fake.State["client"] && !powerProfile.Exists, "0.1 journal recovery");
// One-time settings must survive the independent game session and app restart.
var persistentPath = Path.Combine(dir.FullName, "baseline.json");
var persistent = new Profile(fake, persistentPath, ac, allowPriorities: false);
fake.State["menu"] = false;
fake.State["client"] = fake.State["window"] = true;
ac.Value = PowerMode.Economy;
persistent.Apply(persistent.Plan(["window", "menu"], true));
Check(persistent.Load().Disabled.SequenceEqual(["window"]) && persistent.Load().Completed,
    "One-time snapshot includes only changes");
Check(Throws(() => persistent.Apply(persistent.Plan(["client"], false))) &&
    Throws(() => persistent.Lower(new BackgroundWindow(987, 321, "never.exe"))), "Reject overwrites and persistent process changes");
powerProfile.Apply(powerProfile.Plan(["window", "client", "menu"], true));
Check(powerProfile.Load().PreviousAC == null && powerProfile.Load().Disabled.SequenceEqual(["client"]),
    "Session snapshots only incremental changes");
powerProfile.Restore();
Check(fake.State["client"] && !fake.State["window"] && !fake.State["menu"] &&
    ac.Value == PowerMode.Performance && persistent.Exists, "Session restore preserves baseline");
fake.FailOn = "window";
Check(Throws(persistent.Restore) && persistent.Exists && !persistent.Load().Completed, "Keep one-time snapshot on failed restore");
fake.FailOn = null;
new Profile(fake, persistentPath, ac, allowPriorities: false).Restore();
Check(fake.State["window"] && !fake.State["menu"] && ac.Value == PowerMode.Economy && !persistent.Exists,
    "Restore one-time settings after restart without enabling previously disabled effects");
fake.FailOff = "client";
Check(Throws(() => persistent.Apply(persistent.Plan(["window", "client"], true))) &&
    fake.State["window"] && !persistent.Exists, "One-time failure rolls back only the attempted changes");
fake.FailOff = null;
var standalonePower = new Profile(fake, path, ac, allowPriorities: false, powerOnly: true);
var allAnimations = persistent.Plan(ids, false);
persistent.Apply(allAnimations);
Check(ac.Value == PowerMode.Economy && fake.State.Values.All(on => !on), "One button disables available animations without changing power");
standalonePower.Apply(standalonePower.Plan([], true));
persistent.Restore();
Check(!fake.State["menu"] && fake.State["window"] && ac.Value == PowerMode.Performance && standalonePower.Exists,
    "Animation undo leaves independent AC change in place");
standalonePower.Restore();
Check(ac.Value == PowerMode.Economy && !standalonePower.Exists && !fake.State["menu"], "Independent AC rollback");
var capture = await Capture.Run("test", true, 2, null, CancellationToken.None);
var leaders = Capture.Leaders([new("Cyberpunk2077", -1, 0, 75, 0, false), new("browser", -2, 0, 2.5, 0, false),
    new("Browser", -3, 0, 1, 0, false), new("unavailable", -4, 0, null, 0, false)], @"A:\Cyberpunk2077.exe");
Check(leaders.Length == 1 && leaders[0].Percent == 3.5, "Average CPU grouped by name without the game");
var stressed = capture with { Points = Enumerable.Repeat(new Reading(1, new Sample(92,95,15,16,"AC",100), new GpuData(99,4010,4096,74,1300),true), 12).ToArray() };
Check(stressed.Advice().Count() == 5, "Sustained load advice");
capture.Export(path);
Check(capture.Points.Length == 2 && File.ReadLines(path).Count() == 3, "Live diagnostic and export");
Console.WriteLine(capture.Adapter + "  " + capture.Points[0].Gpu);
File.Delete(path);
dir.Delete();
Console.WriteLine("AC setting " + PowerMode.Describe(new PowerMode().Read()));
Console.WriteLine("Steam detected: " + (Cyberpunk.Detect() != null));
Console.WriteLine(string.Join("\n", Cyberpunk.Describe()));
var real = new WindowsEffects();
Console.WriteLine("Windows read-only checks");
foreach (var e in Effect.All) Console.WriteLine(e.Id + " = " + real.Read(e));
var monitor = new PcMonitor();
var data = monitor.Read();
var rows = await Task.Run(() => PcMonitor.Measure());
Check(monitor.Read().Cpu != null && data.Total > 0 && rows.Count > 0 && rows.Any(t => t.Cpu != null), "Live counters");
Console.WriteLine($"Startup entries: {PcMonitor.Startup().Count}, packages: {Package.Installed().Count()}");
class MockEffects : IEffects
{
    public Dictionary<string, bool> State = Effect.All.ToDictionary(x => x.Id, x => true);
    public string? FailOff, FailOn;
    public bool Read(Effect e) => State[e.Id];
    public void Write(Effect e, bool enabled)
    {
        if (e.Id == (enabled ? FailOn : FailOff)) throw new InvalidOperationException();
        State[e.Id] = enabled;
    }
}
class TestPower : IPowerMode
{
    public bool PluggedIn { get; set; }
    public Guid Value;
    public bool Fail;
    public Guid Read() => Value;
    public void Write(Guid mode)
    {
        if (Fail) throw new InvalidOperationException();
        Value = mode;
    }
}
