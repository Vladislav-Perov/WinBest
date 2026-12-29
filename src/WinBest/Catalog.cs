using Microsoft.Win32;

namespace WinBest;

public record Package(string Name, string Family, string Purpose)
{
    static readonly Package[] Known =
    [
        new("Outlook", "Microsoft.OutlookForWindows_8wekyb3d8bbwe", "Почта и календарь"),
        new("Microsoft Teams", "MSTeams_8wekyb3d8bbwe", "Звонки и чаты"),
        new("Clipchamp", "Clipchamp.Clipchamp_yxz26nhyzhsrt", "Видеоредактор"),
        new("Microsoft Solitaire Collection", "Microsoft.MicrosoftSolitaireCollection_8wekyb3d8bbwe", "Карточные игры"),
        new("Microsoft To Do", "Microsoft.Todos_8wekyb3d8bbwe", "Список задач"),
        new("Связь с телефоном", "Microsoft.YourPhone_8wekyb3d8bbwe", "Синхронизация телефона"),
        new("Новости", "Microsoft.BingNews_8wekyb3d8bbwe", "Лента новостей"),
        new("Погода", "Microsoft.BingWeather_8wekyb3d8bbwe", "Прогноз погоды"),
        new("Центр отзывов", "Microsoft.WindowsFeedbackHub_8wekyb3d8bbwe", "Отчёты и предложения"),
        new("Карты", "Microsoft.WindowsMaps_8wekyb3d8bbwe", "Навигация")
    ];

    public static IEnumerable<Package> Installed()
    {
        using var root = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        var names = root?.GetSubKeyNames() ?? [];
        return Known.Where(package => names.Any(name =>
        {
            var fields = name.Split('_');
            return fields.Length >= 5 && package.Family.Equals(fields[0] + "_" + fields[^1], StringComparison.OrdinalIgnoreCase);
        }));
    }
}
