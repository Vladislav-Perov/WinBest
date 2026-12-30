using Microsoft.Win32;

namespace WinBest;

public record Package(string Name, string Family, string Purpose)
{
    public string Advice => Name switch
    {
        "Outlook" => "Если почта открывается в браузере или другом клиенте, проверьте синхронизацию писем и календаря.",
        "Microsoft Teams" => "Если нужны рабочие или учебные звонки, оставьте Teams и проверьте автозапуск.",
        "Clipchamp" => "Если используете другой редактор, сначала экспортируйте проекты и сохраните исходники.",
        "Microsoft To Do" => "Если ведёте задачи в другом месте, проверьте, что списки синхронизированы.",
        "Связь с телефоном" => "Оставьте, если читаете сообщения или принимаете звонки на ПК.",
        "Записки" => "Перед удалением сохраните заметки и проверьте синхронизацию.",
        "Звукозапись" => "Если пользуетесь другим диктофоном, сохраните сделанные записи.",
        "Power Automate" => "Оставьте, если пользуетесь автоматизацией или рабочими сценариями.",
        "Карты" => "Проверьте, нужны ли вам офлайн-карты.",
        _ => "Можно рассмотреть удаление, если не пользуетесь этой функцией."
    };

    static readonly Package[] Known =
    [
        new("Записки", "Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe", "Заметки на рабочем столе"),
        new("Звукозапись", "Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe", "Запись звука"),
        new("Power Automate", "Microsoft.PowerAutomateDesktop_8wekyb3d8bbwe", "Автоматизация задач"),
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
