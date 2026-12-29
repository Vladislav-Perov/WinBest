using System.Windows;

namespace WinBest;

public partial class App : Application
{
    Mutex? single;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (MainWindow != null) return;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
        single = new Mutex(true, @"Local\WinBest.Optimizer.1", out bool first);
        if (!first)
        {
            MessageBox.Show("WinBest уже запущен. Откройте его на панели задач.", "WinBest");
            Shutdown();
            return;
        }
        MainWindow = new MainWindow();
        MainWindow.Show();
    }
    protected override void OnExit(ExitEventArgs e)
    {
        single?.Dispose();
        base.OnExit(e);
    }
}

