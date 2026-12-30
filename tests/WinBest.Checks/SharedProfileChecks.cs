using System.IO;
using WinBest;

internal static class SharedProfileChecks
{
    internal static void Run(string root, Action<bool, string> check)
    {
        string settings = Path.Combine(root, "prefs-universal.json");
        string a = Path.Combine(root, "Cyberpunk2077.exe");
        string b = Path.Combine(root, "Second.exe");
        string browser = Path.Combine(root, "browser.exe");
        var prefs = new Preferences
        {
            Games = [a, b],
            Common = new() { Effects = ["window"], Diagnose = true, BackgroundApps = [browser] }
        };
        check(prefs.Watched().SequenceEqual([a,b]) && prefs.For(a).Diagnose &&
            prefs.For(b).BackgroundApps.SequenceEqual([browser]) && prefs.For(null).Diagnose,
            "Manual and registered games share all defaults, including Cyberpunk");
        var edit = prefs.For(a);
        edit.Diagnose = false;
        prefs.SetException(a, edit, nameof(edit.Diagnose));
        prefs.Common.Smooth = prefs.Common.BoostAC = true;
        prefs.Common.Effects.Add("menu");
        var selected = prefs.For(a);
        check(!selected.Diagnose && selected.Smooth && selected.BoostAC &&
            selected.Effects.Contains("menu") && prefs.For(b).Diagnose, "Override only one field");
        selected.Effects.Remove("window");
        prefs.SetException(a, selected, "window");
        prefs.Common.Effects.Add("combo");
        check(prefs.For(a).Effects.Contains("combo") && !prefs.For(a).Effects.Contains("window") &&
            prefs.Common.Effects.Contains("window"), "Each effect inherits independently");
        selected = prefs.For(a);
        selected.BackgroundApps.Clear();
        check(prefs.Common.BackgroundApps.Count == 1, "Editing a game cannot mutate the common background list");
        prefs.SetException(a, selected, nameof(edit.BackgroundApps));
        Storage.Save(settings, prefs);
        prefs = Preferences.Load(settings);
        check(prefs.For(a).BackgroundApps.Count == 0 && prefs.For(b).BackgroundApps.Count == 1 &&
            !prefs.For(a).Diagnose && prefs.For(b).Diagnose, "Exceptions and common rules survive restart");
        selected = prefs.For(a);
        selected.Diagnose = true;
        selected.Effects.Add("window");
        selected.BackgroundApps.Add(browser);
        foreach (var key in new[] { nameof(edit.Diagnose), "window", nameof(edit.BackgroundApps) })
            prefs.SetException(a, selected, key);
        check(prefs.Profiles.Count == 0, "Restoring common values clears last exception");
        prefs.Games.Add(browser);
        prefs.FilterBackgroundApps();
        check(prefs.For(null).BackgroundApps.Count == 0, "New games are excluded from common background rules");
        prefs.Common = new();
        check(!prefs.CanWatch() && prefs.Watched().Length == 0, "Skip games without any enabled operations");
        prefs.Profiles[a] = new() { Diagnose = true };
        check(prefs.CanWatch() && prefs.Watched().SequenceEqual([a]), "Single active exception remains watchable");

        File.WriteAllText(settings, """{"Games":["A:\\Test.exe","A:\\B.exe"],"Effects":["client"],"Profiles":{"A:\\Test.exe":{"Effects":[],"Smooth":true}},"Auto":true}""");
        var old = Preferences.Load(settings);
        old.Common.BoostAC = true;
        check(old.For(old.Games[0]).Smooth && !old.For(old.Games[0]).BoostAC && old.For(old.Games[0]).Effects.Count == 0 &&
            old.For(old.Games[1]).BoostAC && old.For(old.Games[1]).Effects.SequenceEqual(["client"]),
            "Keep legacy exceptions intact without opting them into new actions");
        File.Delete(settings);
        check(PcReview.Suggestion("Discord") != null && PcReview.Suggestion("DeviceDriver") == null,
            "Startup hints only for known application names");
    }
}
