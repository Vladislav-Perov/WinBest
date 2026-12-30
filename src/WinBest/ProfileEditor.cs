using System.Windows;
using System.Windows.Controls;

namespace WinBest;

public partial class MainWindow
{
    void ProfilePage()
    {
        Add(Note("Настройте один раз для всех игр. Изменения сохраняются сразу. Для отдельных игр можно переопределить только нужные параметры."));
        Add(Card(Row("Игровой режим", $"В библиотеке — {prefs.Games.Count}. С исключениями — {prefs.Profiles.Count}.",
            Horizontal(Btn("Мои игры", () => ShowGame(null)), SessionButton()), "\uE7FC")));
        Add(Card(Row("Включать автоматически", "Отслеживать добавленные игры, пока WinBest запущен. Для изменения правил выключите автоматику.", AutoControl(), "\uE895")));
        if (!Editable) Add(Note("Завершите профиль и отключите автоматику перед редактированием."));
        var item = prefs.For(null);
        if (prefs.Profiles.Count > 0)
        {
            var unify = Btn("Использовать общий для всех", () =>
            {
                if (!Editable || !Confirm("Удалить индивидуальные настройки игр — " + prefs.Profiles.Count +
                    "? Все игры будут наследовать общий профиль. Список игр и профиль NVIDIA сохранятся.", "Объединить профили?")) return;
                prefs.Profiles.Clear();
                Save(); Navigate(1);
            });
            unify.IsEnabled = Editable;
            Add(Card(Row("Исключения", "Здесь можно сбросить их для всей библиотеки. Для одной игры откройте «Мои игры → Исключения».", unify)));
        }
        ProfileRules(null, item);
        ProfileExtras(null, item);
    }

    void CommitRule(string? game, GameProfile item, string field)
    {
        if (!Editable) return;
        if (game == null) { item.Overrides = null; prefs.Common = item; }
        else prefs.SetException(game, item, field);
        Save();
        Navigate(game == null ? 1 : 2);
    }

    void ProfileRules(string? game, GameProfile item)
    {
        void Switch(string field, string title, string detail, bool current, Action<bool> set)
        {
            var toggle = Toggle(title, current, on => { set(on); CommitRule(game, item, field); });
            toggle.IsEnabled = Editable;
            if (item.Overrides?.Contains(field) == true) title += "   ·   Своё";
            Add(Card(Row(title, detail, toggle), 13));
        }
        Section("На время игры");
        Switch(nameof(item.BoostAC), "Максимальная производительность от сети",
            "Если подключён блок питания. Возможен рост нагрева и шума.", item.BoostAC, v => item.BoostAC = v);
        Switch(nameof(item.Diagnose), "Запись диагностики",
            "До 10 минут. Новый отчёт заменит предыдущий. В Cyberpunk запись завершится после первого встроенного теста.", item.Diagnose, v => item.Diagnose = v);
        Switch(nameof(item.Smooth), "Цель анализа — " + item.Goal,
            "Вкл. — плавность, выкл. — средний FPS. Влияет только на рекомендации.", item.Smooth, v => item.Smooth = v);
    }

    void ProfileExtras(string? game, GameProfile item)
    {
        BackgroundPanel(game, item, () => CommitRule(game, item, nameof(item.BackgroundApps)));
        bool all = item.Effects.Count == WinBest.Effect.All.Length;
        Section("Отключать эффекты во время игры", Editable ? all ? "Снять выбор" : "Выбрать всё" : null, () =>
        {
            if (!Editable) return;
            foreach (var e in WinBest.Effect.All)
            {
                if (all) item.Effects.Remove(e.Id);
                else if (!item.Effects.Contains(e.Id)) item.Effects.Add(e.Id);
                if (game != null) prefs.SetException(game, item, e.Id);
            }
            if (game == null) prefs.Common.Effects = item.Effects;
            Save(); Navigate(page);
        });
        var rows = new StackPanel();
        foreach (var e in WinBest.Effect.All)
        {
            var toggle = Toggle(e.Title, item.Effects.Contains(e.Id), on =>
            {
                if (on) item.Effects.Add(e.Id); else item.Effects.Remove(e.Id);
                CommitRule(game, item, e.Id);
            });
            toggle.IsEnabled = Editable;
            var state = LabelText(effects.Read(e) ? "В Windows включено" : "Уже выключено", 13, "Sub");
            var row = Row(e.Title + (item.Overrides?.Contains(e.Id) == true ? "   ·   Своё" : ""),
                e.Detail, Horizontal(state, toggle));
            row.Margin = new Thickness(0, 6, 0, 6);
            rows.Children.Add(row);
        }
        Add(Card(rows));
        Add(Note("Уже выключенные эффекты пропускаются. Для постоянного отключения откройте «Оптимизация»."));
    }
}
