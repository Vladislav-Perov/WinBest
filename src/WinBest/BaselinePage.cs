using System.Windows;
using System.Windows.Controls;

namespace WinBest;

public partial class MainWindow
{
    void CheckBaseline()
    {
        try
        {
            recoveryNeeded = (baseline.Exists && !baseline.Load().Completed)
                || (powerBaseline.Exists && !powerBaseline.Load().Completed);
        }
        catch { recoveryNeeded = true; }
    }

    bool CanChangeBaseline => !active && !Pending && !locked && captureCancellation == null;

    void ChangeBaseline(bool power, bool undo)
    {
        var target = power ? powerBaseline : baseline;
        if (!CanChangeBaseline || target.Exists != undo) return;
        locked = true;
        revision++;
        games.Stop();
        try
        {
            if (undo)
            {
                var snapshot = target.Load();
                if (Confirm("Вернуть исходные значения для следующих настроек?\n\n" + BaselineSummary(snapshot) +
                    "\n\nДругие настройки и установленные приложения останутся без изменений.", "Отменить разовую настройку?"))
                    target.Restore();
            }
            else
            {
                if (power && !PcMonitor.OnAC)
                    throw new InvalidOperationException("Сначала подключите питание от сети.");
                var plan = power ? target.Plan([], true) : target.Plan(WinBest.Effect.All.Select(e => e.Id), false);
                if (plan.Empty)
                {
                    MessageBox.Show(this, "Выбранные параметры уже установлены. Изменений нет.", "WinBest");
                    return;
                }
                if (!Confirm("Эти изменения сохранятся после закрытия WinBest и перезагрузки.\n\n" +
                    plan.Description + "\n\nОтмена доступна в разделе «Оптимизация → Разовая настройка». Продолжить?",
                    "Применить один раз?")) return;
                target.Apply(plan);
            }
        }
        finally
        {
            locked = false;
            CheckBaseline();
            ConfigureWatch();
            Navigate(8);
        }
    }

    static string BaselineSummary(Snapshot saved)
    {
        var lines = saved.Disabled.Select(id => "• " + WinBest.Effect.Find(id).Title).ToList();
        if (saved.PreviousAC is Guid mode) lines.Add("• Питание от сети до изменения — " + PowerMode.Describe(mode));
        return string.Join("\n", lines);
    }

    static string RestoreLabel(Snapshot snapshot) => snapshot.Completed
        ? $"Снимок от {snapshot.Created.ToLocalTime():dd.MM.yyyy  HH:mm}."
        : "Изменение не завершилось. Повторите восстановление.";

    void BaselinePage()
    {
        var review = PcReview.Scan();
        Section("Проверка ПК", "Проверить снова  ↻", () => Navigate(8));
        Add(Note(review.Hardware + "\nПроверьте рекомендации. Изменения применяются только после подтверждения и сохраняются после выхода из WinBest."));
        if (!CanChangeBaseline)
            Add(Note("Завершите запись и игровой профиль, затем восстановите временные настройки. После этого можно изменить постоянные параметры."));
        var saved = baseline.Exists ? baseline.Load() : null;
        var available = baseline.Preview(WinBest.Effect.All.Select(e => e.Id)).Length;
        var animations = Btn(saved != null ? "Вернуть исходные" :
            available == 0 ? "Уже отключены" : "Отключить все анимации", () => ChangeBaseline(false, saved != null), true);
        animations.IsEnabled = CanChangeBaseline && (saved != null || available > 0 && !recoveryNeeded);
        animations.Height = 48;
        var description = saved != null
            ? RestoreLabel(saved) + " При отмене вернутся только изменённые параметры."
            : $"Включено {available} из {WinBest.Effect.All.Length}. Окна, меню, подсказки, выпадающие списки и прокрутка. Перед применением покажем список.";
        var hero = GlassTile(Row("Анимации Windows", description, animations, "\uE790"));
        hero.Margin = new Thickness(0, 0, 0, 14);
        Add(hero);

        if (saved?.PreviousAC == null)
        {
            var power = powerBaseline.Exists ? powerBaseline.Load() : null;
            var action = Btn(power == null ? "Включить максимум" : "Вернуть питание", () => ChangeBaseline(true, power != null));
            action.IsEnabled = CanChangeBaseline && (power != null || !recoveryNeeded && PcMonitor.OnAC);
            string info = power != null ? RestoreLabel(power) + " Исходный режим — " + PowerMode.Describe(power.PreviousAC!.Value) + "." :
                "От сети — " + review.Power + ". Возможен рост нагрева и шума. Режим батареи не меняется.";
            Add(Card(Row("Максимальная производительность", info, action, "\uE945")));
        }
        ReviewDetails(review);
    }
}
