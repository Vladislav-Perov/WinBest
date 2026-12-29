using System.IO;
using WinBest;

internal static class OptimizationChecks
{
    internal static void Run(string root, Action<bool,string> check)
    {
        string file = Path.Combine(root, "nvidia.json");
        var fake = new MockDriver();
        var tuning = new DriverTuning(fake, file);
        var original = fake.Profile;
        tuning.Apply("Cyberpunk2077.exe", original, true, 60);
        check(tuning.Exists && fake.Profile.Power == new DriverValue(1,true) && fake.Profile.Limit.Value == 60, "NVIDIA applies individual power and cap");
        fake.Profile = fake.Profile with { Limit = new(75,true) };
        new DriverTuning(fake,file).Restore();
        check(!tuning.Exists && fake.Profile.Power == original.Power && fake.Profile.Limit.Value == 75, "NVIDIA rollback preserves driver edits");
        var user = fake.Profile;
        tuning.Apply("Cyberpunk2077.exe", user, false, 0);
        fake.Deny = true;
        bool refused = false;
        try { tuning.Restore(); } catch (IOException) { refused = true; }
        check(refused && tuning.Exists, "Retain NVIDIA snapshot on driver failure");
        fake.Deny = false;
        tuning.Restore();
        check(fake.Profile == user, "Retry NVIDIA rollback restores user override");
        fake.Deny = true;
        try { tuning.Apply("Cyberpunk2077.exe", user, true, 45); } catch (IOException) { }
        check(!tuning.Exists && fake.Profile == user, "NVIDIA change failure does not alter settings");

        string exe = Path.Combine(root, "VideoEditor.exe");
        var process = new BackgroundWindow(5555, 123, exe);
        check(BackgroundPolicy.Allowed(exe, []) && !BackgroundPolicy.Allowed(exe,[exe]) &&
            !BackgroundPolicy.Allowed(Path.Combine(root,"Discord.exe"),[]) &&
            !BackgroundPolicy.Allowed(Path.Combine(Environment.SystemDirectory,"cmd.exe"),[]), "Guard games, Windows, voice chat");
        check(BackgroundPolicy.Busy([new(process, 1)], [new(process,3)],6,12).Single() == process &&
            !BackgroundPolicy.Busy([new(process, 1)], [new(process,1.3)],6,12).Any() &&
            !BackgroundPolicy.Busy([new(process, 1)], [new(process with { Start = 344 },5)],6,12).Any(), "Background threshold and PID reuse");
        var priority = new MockPriority();
        var session = new Profile(new MockEffects(), file, new TestPower(), priority);
        session.Lower(process);
        session.Lower(process);
        check(priority.Lowered == 1 && session.Load().Lowered?.Single() == process, "Persist before lowering once");
        session.ReleaseForeground(process.Pid);
        check(priority.Lowered == 0 && !session.Exists, "Release foreground application and close priority-only snapshot");
        session.Lower(process);
        priority.Deny = true;
        try { session.Restore(); } catch (InvalidOperationException) { }
        check(session.Exists, "Recovery kept after failed priority restoration");
        priority.Deny = false;
        new Profile(new MockEffects(), file, new TestPower(), priority).Restore();
        check(!session.Exists && priority.Lowered == 0, "Priority restored on next start");

        var start = DateTimeOffset.UtcNow.AddSeconds(-20);
        var points = Enumerable.Range(1,20).Select(i => new Reading(i, new Sample(i == 11 ? 96 : 10,55,8,16,"AC",100),
            new GpuData(97,4000,4096,74,(uint)(i == 11 ? 900 : 1550)), true, i == 11 ? new CpuGroup("Editor",12) : null)).ToArray();
        var sensors = new Capture("Cyberpunk", true, "GPU", start, points, []) { GameExe = @"A:\Cyberpunk2077.exe", CounterStart = 1000 };
        var benchFolder = Directory.CreateDirectory(Path.Combine(root, "Benchmark_One"));
        var frames = Path.Combine(benchFolder.FullName,"frames.csv");
        File.WriteAllLines(frames, new[]{"Frame time (ms)"}.Concat(Enumerable.Repeat("10",500)).Append("180").Concat(Enumerable.Repeat("10",480)));
        File.SetLastWriteTimeUtc(frames, start.AddSeconds(15).UtcDateTime);
        var sample = FrameAnalysis.FindRun(sensors, root)!;
        var diagnosis = FrameAnalysis.Explain(sample, sensors);
        check(sample.Spikes.Length == 1 && diagnosis.Details.Single().Contains("Editor") &&
            diagnosis.Details.Single().Contains("VRAM") && diagnosis.Details.Single().Contains("частота") &&
            diagnosis.Alignment.Contains("Примерное"), "Cyberpunk matches frame spikes with CPU, VRAM and falling clocks");
        check(!FrameAnalysis.Explain(sample, sensors with { GameExe = "Different.exe" }).Details.Single().Contains("Editor") &&
            FrameAnalysis.FindRun(sensors with { Start = start.AddDays(-1) },root) == null, "Reject stale and unrelated telemetry");
        var pm = sample with { Metric = "PresentMon", FirstCounter = 1005 };
        check(FrameAnalysis.Explain(pm,sensors).Alignment.Contains("QPC"), "QPC timeline alignment");
        check(FrameAnalysis.Detect([100,100,100],[],100).Length == 0 &&
            FrameAnalysis.Detect([10,60,90,10],[],10).Single().Duration == 90, "Steady low FPS and nearby hitch deduplication");
        File.Delete(frames);
        benchFolder.Delete();
    }

    sealed class MockPriority : IWindowPriorities
    {
        public int Lowered;
        public bool Deny;
        public void Lower(BackgroundWindow target) => Lowered++;
        public void Restore(BackgroundWindow target)
        {
            if (Deny) throw new IOException("Test refusal");
            Lowered--;
        }
    }

    sealed class MockDriver : IDriverProfiles
    {
        public DriverProfile Profile = new("Cyberpunk 2077",2,new(5,false),new(0,false));
        public bool Deny;
        public DriverProfile Read(string exe) => Profile;
        public void Update(string exe, DriverProfile expected, DriverValue? power, DriverValue? limit)
        {
            if (Deny || expected != Profile) throw new IOException("Test refusal");
            Profile = Profile with { Power = power is { Override:false } ? new(5,false) : power ?? Profile.Power,
                Limit = limit is { Override:false } ? new(0,false) : limit ?? Profile.Limit };
        }
    }
}
