using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace WinBest;

// Read only, on demand. A missing preference or an inaccessible section is not a negative result.
internal sealed record PcReview(string Hardware, int? Packages, int? Startup, string[] Suggestions,
    bool? Transparency, bool? Recording, bool? GameMode, string Power)
{
    internal static string? Suggestion(string name)
    {
        string key = name.Trim().ToLowerInvariant();
        if (key == "steam" || key == "epicgameslauncher" || key == "gog galaxy")
            return "Проверьте запуск лаунчера при входе, если открываете игры вручную.";
        if (key is "discord" or "telegram" or "telegram desktop" or "teams" or "msteams" or "skype")
            return "При отключении автозапуска уведомления появятся после открытия приложения.";
        if (key is "spotify" or "spotify launcher" or "ituneshelper")
            return "Если не слушаете музыку сразу после входа, можно запускать проигрыватель вручную.";
        return null;
    }

    static T Read<T>(Func<T> query, T fallback)
    {
        try { return query(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        { return fallback; }
    }

    static bool? Flag(string subkey, string name) => Read<bool?>(() =>
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\" + subkey);
        return key?.GetValue(name) switch { 0 => false, 1 => true, _ => null };
    }, null);

    internal static PcReview Scan()
    {
        var startup = Read<List<RunItem>?>(PcMonitor.Startup, null);
        var gpu = Read(PcMonitor.Graphics, []);
        var memory = Read(() => $"{new PcMonitor().Read().Total:F1} ГиБ ОЗУ", "");
        var cpu = Read(() => PcMonitor.Processor, "");
        var hardware = string.Join("   ·   ", new[] { cpu, memory, string.Join(" / ", gpu) }.Where(s => s.Length > 0));
        return new(hardware, Read<int?>(() => Package.Installed().Count(), null), startup?.Count,
            startup?.Where(i => Suggestion(i.Name) != null).Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [],
            Flag(@"Windows\CurrentVersion\Themes\Personalize", "EnableTransparency"),
            Flag(@"Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled"),
            Flag("GameBar", "AutoGameModeEnabled"), Read(() => PowerMode.Describe(new PowerMode().Read()), "не определён"));
    }
}

public partial class MainWindow
{
    bool moreChecks;
    void ReviewDetails(PcReview review)
    {
        Section("Что ещё проверить", moreChecks ? "Свернуть  ↑" : "Все параметры  ↓", () => { moreChecks = !moreChecks; Navigate(8); });
        string count = review.Packages is int n ? $"Совпадений в каталоге — {n}." : "Каталог недоступен.";
        string startup = review.Startup is int total ? $"В автозагрузке найдено записей — {total}, включая возможные отключённые." :
            "Не удалось прочитать автозагрузку.";
        if (review.Suggestions.Length > 0)
            startup += " Проверьте запуск при входе — " + string.Join(", ", review.Suggestions.Take(4)) + ".";
        Add(Card(Row("Приложения и автозагрузка", count + " " + startup, Btn("Рекомендации  →", () => Navigate(4)), "\uE71D")));
        void Setting(string name, bool? value, string detail, string uri, string icon)
        {
            string flag = value switch { true => "вкл.", false => "выкл.", null => "проверьте в Windows" };
            Add(Card(Row(name + "   ·   " + flag, detail, Settings(uri), icon)));
        }
        Setting("Фоновая запись", review.Recording, "Если не сохраняете последние моменты игры, проверьте опцию записи в фоне.", "gaming-gamedvr", "\uE714");
        Setting("Игровой режим Windows", review.GameMode, "Встроенная настройка Windows работает независимо от профиля WinBest.", "gaming-gamemode", "\uE7FC");
        if (moreChecks)
        {
            Setting("Прозрачность", review.Transparency, "Отключите по желанию. WinBest перечитает настройку при следующем запуске.", "easeofaccess-visualeffects", "\uE790");
            Add(Card(Row("Виджеты панели задач", "Если не используете ленту, скройте кнопку в параметрах панели задач.", Settings("taskbar"), "\uE7F4")));
            Add(Card(Row("Советы и предложения", "Проверьте дополнительные параметры уведомлений Windows.", Settings("notifications"), "\uE7E7")));
            Add(Card(Row("Выбор видеокарты", "Укажите производительный GPU для нужной игры, если в системе несколько адаптеров.", Settings("display-advancedgraphics"), "\uE7F4")));
            Add(Card(Row("Нагрузка фоновых программ", "Сравните загрузку ЦП за 1 и 10 секунд перед изменением правил фона.", Btn("Процессы  →", () => Navigate(3)), "\uE9D2")));
        }
        Add(Note("Статусы получены из параметров текущего пользователя. Если значение недоступно, проверьте его в Windows. Ручные изменения в Windows в снимки WinBest не входят."));
    }
}
