using Microsoft.Win32;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WinBest;

public partial class MainWindow
{
    static readonly int[] Spaces = [0, 7, 5, 8];
    static readonly string[] SpaceNames = ["Главная", "Разбор", "Сравнение", "Оптимизация"];

    void SetupShell()
    {
        bool high = SystemParameters.HighContrast;
        if (high || Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency", 1) is 0)
        {
            Resources["Glass"] = new SolidColorBrush(Color.FromRgb(47, 29, 39));
            Resources["Panel"] = new SolidColorBrush(Color.FromRgb(30, 23, 31));
        }
        if (high)
        {
            Panorama.Visibility = Scrim.Visibility = Visibility.Collapsed;
            Background = SystemColors.WindowBrush;
            foreach (var key in new[] { "Glass", "Panel", "Primary", "Tint" }) Resources[key] = Background;
            foreach (var key in new[] { "Text", "Sub", "Line", "Edge", "Accent", "Green" }) Resources[key] = SystemColors.WindowTextBrush;
            Resources[typeof(Button)] = new Style(typeof(Button), (Style)FindResource(typeof(Button)))
            {
                Setters = { new Setter(BackgroundProperty, Background), new Setter(BorderBrushProperty, SystemColors.WindowTextBrush) }
            };
        }
        for (int i = 0; i < Spaces.Length; i++)
        {
            int target = Spaces[i];
            var tab = Btn("", () => Navigate(target));
            tab.Height = 42;
            tab.Padding = new Thickness(11, 0, 11, 0);
            tab.Margin = new Thickness(0, 0, 3, 0);
            tab.ToolTip = $"{SpaceNames[i]}  ·  Alt+{i+1}";
            AutomationProperties.SetName(tab, SpaceNames[i]);
            Menu.Children.Add(tab);
        }
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Alt || e.SystemKey < Key.D1 || e.SystemKey > Key.D4) return;
            Navigate(Spaces[e.SystemKey - Key.D1]);
            e.Handled = true;
        };
        SizeChanged += (_, _) => PowerPanel.Visibility = ActualWidth >= 1030 ? Visibility.Visible : Visibility.Collapsed;
    }

    void RefreshShell(int index)
    {
        int selected = index switch { 0 or 1 or 2 or 9 => 0, 7 => 1, 5 => 2, _ => 3 };
        for (int i = 0; i < Menu.Children.Count; i++)
        {
            var b = (Button)Menu.Children[i];
            bool current = i == selected;
            var number = LabelText($"0{i+1}", 13, current ? "Text" : "Sub");
            number.FontFamily = new FontFamily("Consolas");
            b.Content = Horizontal(number, LabelText(SpaceNames[i], 15, "Text", true));
            b.Background = current ? BrushOf("Tint") : Brushes.Transparent;
            b.BorderBrush = current ? BrushOf("Edge") : Brushes.Transparent;
            if (current && !SystemParameters.HighContrast) b.Background = new SolidColorBrush(Color.FromRgb(145, 35, 67));
        }
        PowerLabel.Text = PcMonitor.OnAC ? "От сети" : "Питание";
        Heading.Text = index == 7 ? "Разбор просадок" : index == 2 && editingGame != null ? "Профиль игры" : Titles[index];
        SubHeader.Visibility = index == 0 ? Visibility.Collapsed : Visibility.Visible;
        Panorama.Opacity = index == 0 ? 1 : .22;
        SubMenu.Children.Clear();
        void Link(string text, Action click, bool current = false)
        {
            var b = Btn(text, click);
            b.Margin = new Thickness(7, 0, 0, 0);
            b.Padding = new Thickness(11, 9, 11, 9);
            if (current) { b.Background = BrushOf("Tint"); b.Foreground = BrushOf("Accent"); }
            SubMenu.Children.Add(b);
        }
        if (selected == 0 && index != 0)
        {
            Link("Мои игры", () => ShowGame(null), index == 2 && editingGame == null);
            Link("Steam", () => OpenSteam(), index == 9);
            Link("Общий профиль", () => Navigate(1), index == 1);
        }
        if (selected == 3)
        {
            Link("Разовая настройка", () => Navigate(8), index == 8);
            Link("Процессы", () => Navigate(3), index == 3);
            Link("Приложения", () => Navigate(4), index == 4);
            Link("Windows", () => Navigate(6), index == 6);
        }
        if (index == 5) Link("К диагностике", () => Navigate(7));
        if (index == 7) Link("Сравнить замеры", () => Navigate(5));
        SessionControls();
    }

    void SessionControls()
    {
        UpdateStatus();
        SessionBar.Visibility = active || suspended || captureCancellation != null && page != 7 ? Visibility.Visible : Visibility.Collapsed;
        SessionActions.Children.Clear();
        if (captureCancellation != null && page != 7)
        {
            SessionActions.Children.Add(Btn("Идёт запись  →", () => Navigate(7)));
            var stop = Btn("Остановить запись", () => captureCancellation?.Cancel(), true);
            stop.Margin = new Thickness(10, 0, 0, 0);
            SessionActions.Children.Add(stop);
        }
        if (active)
        {
            var stop = SessionButton();
            stop.Margin = new Thickness(10, 0, 0, 0);
            SessionActions.Children.Add(stop);
        }
    }

    Border GlassTile(UIElement child, int padding = 24) => new()
    {
        Background = BrushOf("Glass"), Padding = new Thickness(padding),
        BorderBrush = BrushOf("Edge"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(24), Child = child
    };

    Button CommandButton(string label, string icon, Action click, bool primary = false)
    {
        var b = Btn("", click, primary);
        b.Content = Horizontal(Glyph(icon, 17, "Text"), LabelText(label, 15, "Text", true));
        b.Height = 48;
        b.Padding = new Thickness(17, 0, 17, 0);
        AutomationProperties.SetName(b, label);
        return b;
    }

    Button InlineAction(string text, Action click)
    {
        var b = Btn(text, click);
        b.Foreground = BrushOf("Accent");
        b.BorderBrush = b.Background = Brushes.Transparent;
        b.Padding = new Thickness(2, 5, 2, 5);
        return b;
    }
}
