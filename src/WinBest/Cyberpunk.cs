using Microsoft.Win32;
using System.IO;
using System.Text.Json;

namespace WinBest;

public static class Cyberpunk
{
    const string Exe = "Cyberpunk2077.exe";
    public static bool IsGame(string? path) => string.Equals(Path.GetFileName(path), Exe, StringComparison.OrdinalIgnoreCase);
    public static string? Detect()
    {
        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        foreach (var prefix in new[] { @"SOFTWARE\Microsoft", @"SOFTWARE\WOW6432Node\Microsoft" })
        {
            try
            {
                using var key = root.OpenSubKey(prefix + @"\Windows\CurrentVersion\Uninstall\Steam App 1091500");
                if (key?.GetValue("InstallLocation") is not string dir || !Path.IsPathFullyQualified(dir)) continue;
                var exe = Path.Combine(dir, "bin", "x64", Exe);
                if (File.Exists(exe)) return exe;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        }
        return null;
    }

    public static string[] Runs(string? folder = null)
    {
        folder ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"CD Projekt Red\Cyberpunk 2077\benchmarkResults");
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateDirectories(folder, "benchmark_*")
            .Select(d => Path.Combine(d, "frames.csv")).Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc).Take(20).ToArray();
    }

    public static string[] Describe(string? path = null)
    {
        path ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"CD Projekt Red\Cyberpunk 2077\UserSettings.json");
        if (!File.Exists(path)) return ["Сохранённые настройки пока недоступны. Запустите игру и сохраните параметры."];
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var settings = new Dictionary<string, string>();
        foreach (var group in doc.RootElement.GetProperty("data").EnumerateArray())
        {
            if (!group.TryGetProperty("options", out var options)) continue;
            foreach (var option in options.EnumerateArray())
                if (option.TryGetProperty("name", out var name) && option.TryGetProperty("value", out var value))
                    settings[group.GetProperty("group_name").GetString() + "/" + name.GetString()] = value.ToString();
        }
        string Get(string key) => settings.GetValueOrDefault(key, "—");
        string Preset(string key) => Get("/graphics/presets/" + key);
        string Video(string key) => Get("/video/display/" + key);
        string scale = Preset("ResolutionScaling");
        string mode = Preset(scale);
        string limit = Video("MaximumFPS_OnOff") switch { "True" => Video("MaximumFPS_Value"), "False" => "выкл.", _ => "—" };
        string rt = Get("/graphics/raytracing/RayTracing") switch { "True" => "вкл.", "False" => "выкл.", _ => "—" };
        return [
            $"{Video("Resolution")}   ·   {scale} {(mode == "—" ? "" : mode)}   ·   Лимит FPS — {limit}",
            $"Текстуры — {Preset("TextureQuality")}   ·   Толпа — {Get("/graphics/performance/CrowdDensity")}   ·   Трассировка — {rt}",
            $"Генерация кадров — {Preset("FrameGeneration")}   ·   Контактные тени — {Get("/graphics/advanced/ContactShadows") switch { "True" => "вкл.", "False" => "выкл.", _ => "—" }}",
            mode == "Auto" ? $"Отдельный тест графики — сравните {scale} Auto с фиксированным Quality при одинаковом питании." :
                "Проверьте один параметр за прогон. Не меняйте одновременно масштабирование и лимит кадров."
        ];
    }
}
