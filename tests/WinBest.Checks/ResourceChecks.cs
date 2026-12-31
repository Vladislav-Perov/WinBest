using System.IO;

namespace WinBest;

static class ResourceChecks
{
    static ProcessActivity Activity(int i, string node = "adapter0_3", double latency = 31)
    {
        bool peak = i == 5;
        return ProcessActivity.Build(i - 1, new()
        {
            [501] = new(501, 111, "Cyberpunk2077", true, null, 2, 0),
            [502] = new(502, 222, "Browser", false, null, 0, 0),
            [503] = new(503, 333, "Updater", false, null, 0, peak ? 25 : 0)
        }, [new(501, "adapter0_3", "3D", 74), new(502, node, "3D", peak ? 19 : 3),
            new(502, "adapter0_4", "VideoDecode", 23)], true, peak ? latency : 1);
    }

    internal static Capture Demo() => new("Cyberpunk 2077", true, "Демо", DateTimeOffset.Now.AddSeconds(-10),
        Enumerable.Range(1,10).Select(i => new Reading(i, new(69, 56, 8, 16, "От сети", 100),
            new(89, 2800, 4096, 74, 1510), true) { Activity = Activity(i) }).ToArray(), [])
        { GameExe = @"D:\Games\Cyberpunk2077.exe", CounterStart = 1000 };

    internal static Benchmark RunFor(Capture demo) => new("Cyberpunk2077.exe", 1000, 0, 10, 100, 52, 21, 1,
        Enumerable.Range(0, 200).Select(i => i == 90 ? 73d : 10 + Math.Sin(i)).ToArray(), null, 1, "", "demo", "Cyberpunk", null)
        { Spikes = [new(4.5, 73, null)], MedianMs = 10, Saved = demo.Start.AddSeconds(10), ProcessId = 501 };

    internal static void Run(string dir, Action<bool,string> check)
    {
        byte[] record = new byte[544];
        BitConverter.GetBytes(1).CopyTo(record, 4);
        BitConverter.GetBytes(111L).CopyTo(record, 32);
        BitConverter.GetBytes(501L).CopyTo(record, 80);
        BitConverter.GetBytes(1024L).CopyTo(record, 392);
        check(DiskCounters.Parse(record)?[(501,111)].Read == 1024 && DiskCounters.Parse(record[..403]) == null,
            "Extended disk accounting checks thread bounds");
        BitConverter.GetBytes(int.MaxValue).CopyTo(record, 4);
        check(DiskCounters.Parse(record) == null, "Reject corrupt process record");
        check(ProcessActivity.Rates(new(0,0), new(1048576,2097152), .5) == (2,4) &&
            ProcessActivity.Rates(new(1,1), new(0,2), 1).Read == null &&
            ProcessActivity.Rates(null, new(1,1), 1).Read == null &&
            ProcessActivity.Rates(new(0,0), new(1,1), 3).Write == null, "Disk rates reject resets, missing baseline and gaps");
        var gpu = EngineLoad.Parse("pid_501_luid_0x0_0x1_phys_0_eng_3_engtype_3D", 72);
        check(gpu is { Pid:501, Type:"3D", Key:"_luid_0x0_0x1_phys_0_eng_3" } &&
            EngineLoad.Parse("pid_bad", 50) == null, "GPU engine identity");
        var peak = Activity(5);
        check(peak.Competitor?.Engine?.Percent == 19 && peak.Rows.Single(a => a.Pid == 502).Engine?.Percent == 23,
            "Busiest GPU engine is separate from the shared node");
        check(Activity(5, "adapter1_3").Competitor == null && Activity(5, "adapter0_8").Competitor == null &&
            Activity(4).Competitor == null, "No cross-adapter, cross-engine or weak GPU warnings");
        check(!Activity(5, "adapter1_3", 1).Clues(null).Any() && !peak.Clues(999).Any() &&
            !(peak with { Rows = [..peak.Rows.Where(r => !r.Game)] }).Clues(null).Any(), "Disk activity needs delay and matching game");
        var demo = Demo();
        var run = RunFor(demo) with { Metric = "PresentMon", FirstCounter = 1000 };
        string clue = FrameAnalysis.Explain(run, demo).Details.Single();
        check(clue.Contains("Browser") && clue.Contains("Updater") &&
            !FrameAnalysis.Explain(run with { FirstCounter = 999 }, demo).Details.Single().Contains("Updater"),
            "QPC aligns a hitch with the exact sensor interval");
        check(FrameAnalysis.Offset(run with { ProcessId = 999 }, demo, out _) == null &&
            FrameAnalysis.Offset(run with { Skipped = 1 }, demo, out _) == null &&
            FrameAnalysis.Offset(run with { Game = "other.exe" }, demo, out _) == null, "Reject mismatched PID, missing frames and wrong application");
        check(ResourceReport.Leaders(demo, false).Last().At == 5, "Peak time tracks the process instance");
        var repeat = run with { Spikes = [new(4.5, 73, null), new(6.7, 68, null)] };
        var typical = demo with { Points = demo.Points.Select(p => p with { Activity = peak with { From = p.Seconds - 1 } }).ToArray() };
        check(ResourceReport.Recurrence(typical, repeat, 0).Count(x => x.Contains("8 из 8") && x.Contains("не реже")) == 2,
            "Report when GPU and disk signals are equally common without hitches");
        var rare = demo with { Points = demo.Points.Select(p => p.Seconds == 7 ? p with { Activity = peak with { From = 6 } } : p).ToArray() };
        check(ResourceReport.Recurrence(rare, repeat, 0).Count(x => x.Contains("2 из 2") && x.Contains("0 из 8")) == 2 &&
            !ResourceReport.Recurrence(rare, run, 0).Any(), "Compare repeated signals with non-hitch intervals only when enough exist");
        var path = Path.Combine(dir, "resources.csv");
        peak.Rows[0] = peak.Rows[0] with { Name = "=test" };
        ResourceReport.Export(demo with { Points = [demo.Points[4] with { Activity = peak }] }, path);
        var csv = File.ReadAllText(path);
        check(csv.Contains("\"'=test\"") && csv.Contains("25.0000") && !csv.Contains(@"D:\"), "Local process export excludes paths and escapes spreadsheets");
        File.Delete(path);
    }
}
