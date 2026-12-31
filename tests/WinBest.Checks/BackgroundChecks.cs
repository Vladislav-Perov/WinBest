using System.Diagnostics;
using System.IO;
using WinBest;

internal static class BackgroundChecks
{
    sealed class Priorities : IWindowPriorities
    {
        public bool Skip, Fail;
        public readonly HashSet<BackgroundWindow> Lowered = [];
        public bool Lower(BackgroundWindow target) => !Skip && Lowered.Add(target);
        public void Restore(BackgroundWindow target)
        {
            if (Fail) throw new IOException("Access denied");
            Lowered.Remove(target);
        }
    }

    internal static void Run(string root, Action<bool, string> check)
    {
        string file = Path.Combine(root, "background-session.json");
        var api = new Priorities();
        var effects = new MockEffects();
        var profile = new Profile(effects, file, new TestPower(), api);
        var session = new BackgroundSession(profile);
        var app = new BackgroundWindow(777, 500, Path.Combine(root, "Editor.exe"));
        double time = 0, cpu = 0;
        void Tick(double percent, double? total = 90, int foreground = 9, double elapsed = 3)
        {
            time += elapsed;
            cpu += percent / 100 * elapsed * 8;
            var priority = api.Lowered.Contains(app) ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
            session.Update(new(time, total, [new(app, cpu, 1024, priority)]), foreground, 8);
        }
        check(new[] { "OBS64", "TeamSpeak", "DiscordPTB", "avp", "nvidia overlay", "GalaxyClient" }
            .All(name => !BackgroundPolicy.Allowed(Path.Combine(root, name + ".exe"), [])), "Guard known recording, audio, driver and security apps");
        Tick(0, null); Tick(7, 42); Tick(7, 42); Tick(9); Tick(0);
        check(!profile.Exists && session.Count == 0, "Skip short CPU spikes and spare machine capacity");
        Tick(4); Tick(4, 75);
        check(session.Count == 1 && session.Owns(app.Path) && profile.Load().Lowered?.Single() == app,
            "Two sustained samples of app and system CPU lower priority");
        Tick(0); Tick(3); Tick(1.5, 65);
        check(session.Count == 1 && session.Changes == 1, "Hysteresis avoids priority churn");
        Tick(0); Tick(0);
        check(session.Count == 0 && !profile.Exists && api.Lowered.Count == 0, "Idle window is released during a session");
        Tick(5); Tick(5); Tick(5, 30); Tick(5, 30);
        check(session.Count == 0 && session.Changes == 2, "Release a busy app when system pressure falls");
        Tick(5); Tick(5); session.Focus(app.Pid);
        check(session.Count == 0 && !profile.Exists && session.History.Contains("фокусе"), "Foreground releases without waiting for CPU sampling");
        Tick(5, foreground: app.Pid); Tick(5); Tick(5);
        check(session.Count == 0, "Foreground time excluded from both CPU intervals");
        Tick(5); Tick(5, null);
        check(session.Count == 0 && session.Changes == 4, "Missing CPU reading releases a tracked window");
        Tick(5); Tick(5, elapsed: 40);
        check(session.Count == 0, "Stale intervals cannot trigger a change");
        Tick(5);
        app = app with { Start = 600 };
        Tick(5); Tick(5);
        check(session.Count == 0, "Reused PID needs a new measurement history");
        Tick(5);
        api.Lowered.Clear(); // someone else set the priority back to normal
        Tick(5); Tick(5); Tick(5);
        check(!profile.Exists && session.Count == 0, "Respect manual priority change for rest of process lifetime");
        app = app with { Start = 700 };
        Tick(5); Tick(5); Tick(5);
        check(session.Count == 1 && session.History.Split('\n').Length == 8, "New instance eligible with bounded event history");
        session.Update(new(time += 3, 92, []), 9, 8);
        check(session.Count == 0 && !profile.Exists, "Release missing windows and prune stale journal records");
        api.Skip = true;
        Tick(5); Tick(5); Tick(5);
        check(session.Count == 0 && !profile.Exists, "No false ownership when focus or priority changed before write");
        profile.Apply([Effect.Find("window")]);
        check(!profile.Lower(app) && profile.Load().Lowered == null && !effects.State["window"], "Skipped change preserves original session journal");
        api.Skip = false;
        profile.Lower(app);
        var other = app with { Pid = 788 };
        profile.Lower(other);
        profile.Release(app);
        check(profile.Load().Lowered?.Single() == other, "Release only the exact window identity");
        api.Fail = true;
        try { profile.ReleasePriorities(); } catch (InvalidOperationException) { }
        check(profile.Load().Lowered?.Single() == other, "Failed selective restore keeps a retryable snapshot");
        api.Fail = false;
        profile.ReleasePriorities();
        check(!effects.State["window"] && api.Lowered.Count == 0 && profile.Load().Lowered?.Length == 0, "Pause background rules independently of game effects");
        profile.Restore();

        var slow = app with { Path = Path.Combine(root, "Other.exe"), Pid = 789 };
        var first = new BackgroundSample(0, null, [new(app, 0), new(other, 0), new(slow, 0)]);
        var middle = new BackgroundSample(3, 87, [new(app, 1), new(other, .2), new(slow, 2)]);
        var last = new BackgroundSample(6, 90, [new(app, 2, 1024), new(other, .3), new(slow, 2.1)]);
        var capture = new Capture("Test", false, "GPU", DateTimeOffset.UtcNow, [], [new("editor", 5)]);
        var ranked = BackgroundPicker.Rank(first, middle, last, 8, capture);
        check(ranked is [{ Sustained:true, LastCapture:5, Memory:1024 }, { Sustained:false }] && ranked[0].Path == app.Path,
            "Picker ranks sustained CPU above spikes, uses report as hint and groups exact EXE paths");
        Capture Report(string name, int count) => capture with
        {
            Points = Enumerable.Range(0, 10).Select(i => new Reading(i, new Sample(i < count ? 85 : 12, 65, 5, 8, "", 30),
                null, true, new CpuGroup(name, 6))).ToArray()
        };
        check(BackgroundPicker.Suggest(Report("Editor", 3), [])?.Contains("Editor") == true &&
            BackgroundPicker.Suggest(Report("Editor", 2), []) == null &&
            BackgroundPicker.Suggest(Report("Editor", 7), [app.Path]) == null &&
            BackgroundPicker.Suggest(Report("Discord", 6), []) == null,
            "Report hints require recurring CPU pressure, skip protected apps and registered games");
    }
}
