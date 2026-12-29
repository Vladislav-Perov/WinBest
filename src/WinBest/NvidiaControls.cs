using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace WinBest;

public partial class MainWindow
{
    readonly NvidiaDriver nvidia = new();
    readonly DriverTuning tuning;
    internal (string Game, DriverProfile Info)? driverView;

    void NvidiaRestore()
    {
        if (!tuning.Exists) return;
        var undo = Btn("Вернуть NVIDIA", () =>
        {
            var saved = tuning.Load();
            if (!Confirm($"Вернуть сохранённые значения профиля «{saved.Before.Name}»? Изменённые после применения параметры останутся как есть.", "Откат NVIDIA")) return;
            tuning.Restore();
            driverView = null;
            Navigate(2);
        });
        Add(Card(Row("Сохранён снимок NVIDIA", "Изменения действуют до ручного возврата. Перед восстановлением закройте игру.", undo)));
    }

    void NvidiaPanel(string game)
    {
        string exe = Path.GetFileName(game);
        Section("Профиль NVIDIA", "Прочитать  ↻", () =>
        {
            driverView = (game, nvidia.Read(exe));
            Navigate(2);
        });
        NvidiaRestore();
        if (driverView is not { } pair || pair.Game != game)
        {
            Add(Note("Прочитайте профиль драйвера перед запуском игры. Общие настройки NVIDIA не меняются."));
            return;
        }
        var original = pair.Info;
        string mode = original.Power.Value switch
        {
            0 => "Адаптивный", 1 => "Максимальная производительность", 2 => "Управление драйвером",
            3 => "Постоянная производительность", 4 => "Экономия", 5 => "Оптимальный", _ => "Другой"
        };
        string fps = original.Limit.Value == 0 ? "выключен" : $"{original.Limit.Value} FPS";
        Add(Note($"{original.Name}   ·   Приложений в профиле — {original.Apps}\nПитание — {mode}. Ограничитель — {fps}."));
        if (tuning.Exists) return;
        var boost = Toggle("Максимальная производительность NVIDIA", false, _ => {});
        boost.IsEnabled = original.Power.Value != 1;
        var input = new TextBox { Width = 84, Padding = new Thickness(10,6,10,6), Background = BrushOf("Panel"),
            Foreground = BrushOf("Text"), CaretBrush = BrushOf("Text"), BorderBrush = BrushOf("Line"), ToolTip = "Лимит FPS" };
        Add(Card(Row("Максимальная производительность NVIDIA", "Только для проверки нестабильных частот. Возможен рост нагрева и шума.", boost)));
        Add(Card(Row("Лимит драйвера", "Пусто — без изменений. 0 — выключить. От 20 до 1000 FPS — ограничить. Избегайте двух ограничителей одновременно.", input)));
        var apply = Btn("Применить NVIDIA", () =>
        {
            uint? limit = null;
            if (!string.IsNullOrWhiteSpace(input.Text))
            {
                if (!uint.TryParse(input.Text, out uint value) || value is > 1000 or (> 0 and < 20))
                    throw new InvalidOperationException("Введите 0 или целое число от 20 до 1000.");
                limit = value;
            }
            bool performance = boost.IsChecked == true;
            if (!performance && (limit == null || limit == original.Limit.Value)) throw new InvalidOperationException("Изменения не выбраны.");
            string changes = (performance ? "\n• Максимальная производительность" : "") +
                (limit.HasValue ? limit == 0 ? "\n• Снять лимит FPS" : $"\n• Лимит {limit} FPS" : "");
            if (!Confirm($"Изменить профиль драйвера «{original.Name}»? Приложений в профиле — {original.Apps}. Все они получат изменения.{changes}\n\nСнимок останется после закрытия WinBest. Для отката используйте «Вернуть NVIDIA».", "Применить настройки драйвера?")) return;
            try { tuning.Apply(exe, original, performance, limit); }
            finally { driverView = null; Navigate(2); }
        });
        apply.IsEnabled = !active && !Pending;
        Add(Card(Row("Отдельное изменение драйвера", "Перед применением закройте игру. Изменения сохраняются до ручного отката для всего профиля NVIDIA.", apply)));
    }
}
