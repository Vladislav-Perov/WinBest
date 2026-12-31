using System.IO;
namespace WinBest;

internal static class HistoryChecks
{
    internal static void Demo(RunHistory history)
    {
        var run = ResourceChecks.RunFor(ResourceChecks.Demo());
        for (int i = 0; i < 6; i++)
        {
            bool baseline = i % 2 == 0;
            history.Remember(run with { Saved = run.Saved.AddMinutes(-20 + i * 3), Seconds = 60,
                Source = @"C:\Private\frames.csv", StreamLabel = "PID 12345", Average = (baseline ? 60 : 62) + i * .3,
                Low = (baseline ? 36 : 43) + i * .2, P99 = (baseline ? 27 : 22) - i * .2, Hitches = baseline ? 8 : 3 },
                baseline ? "Без профиля при старте" : "Профиль при старте", true);
            history.Assign(history.Items[0], i % 2);
        }
    }

    internal static void Run(string folder, Action<bool,string> check)
    {
        var history = new RunHistory();
        Demo(history);
        check(history.Compare().Count() == 5 && RunHistory.Median([1, 4, 2, 3]) == 2.5 &&
            history.Previous(history.Items[0].Run) == history.Items[1], "Automatic previous run and multi-session medians");
        var file = Path.Combine(folder, "history.json");
        Storage.Save(file, history.Items);
        var text = File.ReadAllText(file);
        check(!text.Contains("Private") && !text.Contains("12345"), "History strips CSV path and process label");
        history.Load(file);
        check(history.Items.Count == 6 && history.Items.All(x => x.Run.ProcessId == null && x.Run.FirstCounter == null) &&
            history.Items.Count(x => x.Side == 0) == 3, "Local history reloads without raw PID or counter");
        File.Delete(file);
        var item = history.Items[0];
        history.Remember(item.Run, "Duplicate", null);
        check(history.Items.Count == 6 && history.Items[0].Side == 1, "Duplicate CSV keeps its group");
        history.Assign(item, 1);
        check(history.Items[0].Side == -1, "Click again to remove an A/B assignment");
        history.Items[0] = item with { Run = item.Run with { Seconds = 20 } };
        check(!history.Compare().Any(x => x.StartsWith("FPS")), "Reject incompatible durations in series");
        history.Items[0] = item with { Run = item.Run with { Metric = "PresentMon" } };
        check(history.Compare().Single().Contains("источники"), "Prevent mixed sources");
        for (int i = 1; i < 40; i++) history.Remember(item.Run with { Saved = item.Run.Saved.AddMinutes(i) }, "Test", true);
        check(history.Items.Count == RunHistory.Limit && history.Items[^1].Run.Saved > item.Run.Saved, "Bound history to newest 24 sessions");
        var parent = new TaskRow("Browser", 101, 100, 4, 100, true);
        var child = new TaskRow("browser", 102, 150, 6, 10, false) { Parent = 101 };
        var other = child with { Pid = 103, Start = 90 };
        var unrelated = child with { Pid = 104, Name = "Game" };
        var groups = TaskRow.Group([parent, child, other, unrelated]).ToArray();
        check(groups.Length == 3 && groups[0] is { Memory:110, Cpu:10, Children.Length:2, Window:false },
            "Group same-name descendants only, protect PID reuse and disable group actions");
        var demo = ResourceChecks.Demo();
        var run = ResourceChecks.RunFor(demo);
        demo.Points[4] = demo.Points[4] with { Cores = new() { ["0/7"] = 98 } };
        var result = FrameAnalysis.Explain(run, demo);
        check(result.Details[0].Contains("0/7"), "Busy individual processor during moderate total CPU");
        demo.Export(file);
        check(File.ReadLines(file).First().EndsWith("cpu_0_7_pct") && File.ReadLines(file).Skip(5).First().EndsWith(",98.00"),
            "Logical CPU values in sensor export");
        File.Delete(file);
    }
}
