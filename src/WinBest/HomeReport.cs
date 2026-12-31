using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace WinBest;

public partial class MainWindow
{
    void HomeReport()
    {
        bool running = captureCancellation != null;
        var run = linkedRun;
        Capture? sensors = report;
        bool imported = false;
        for (int i = 1; i >= 0; i--)
        {
            if (results[i] is not { } other || run != null && run.Saved >= other.Saved) continue;
            run = other;
            sensors = comparisons[i];
            imported = true;
        }
        if (run == null && report == null && history.Items.FirstOrDefault() is { } stored)
            run = stored.Run;
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.33, GridUnitType.Star), MinWidth = 315 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.67, GridUnitType.Star) });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,20,0) };
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        body.Children.Add(left);
        var divide = new Border { Child = right, BorderBrush = BrushOf("Line"), BorderThickness = new Thickness(1,0,0,0),
            Padding = new Thickness(24,0,0,0) };
        Grid.SetColumn(divide, 1);
        body.Children.Add(divide);
        if (!running && run != null)
        {
            var gameName = string.IsNullOrWhiteSpace(run.Game) ? "Замер FPS" : GameName(run.Game);
            bool historical = run.Source == "История";
            var title = InlineAction((historical ? "История · " : imported ? "CSV · " : "") + gameName + "  ↗", () =>
            {
                if (historical) historyOpen = true;
                Navigate(imported || historical ? 5 : 7);
            });
            title.HorizontalAlignment = HorizontalAlignment.Left;
            title.FontSize = 19;
            title.ToolTip = run.Source;
            left.Children.Add(title);
            left.Children.Add(LabelText($"{run.Saved.LocalDateTime:dd.MM  HH:mm}    ·    {run.Seconds:F1} с", 14,"Sub"));
            StackPanel Metric(string name, string amount)
            {
                var m = new StackPanel();
                m.Children.Add(LabelText(amount, 24, "Text", true));
                m.Children.Add(LabelText(name, 13, "Sub"));
                return m;
            }
            var metrics = Columns(Metric("Ср. FPS", $"{run.Average:F1}"), Metric("1% low", $"{run.Low:F1}"), Metric("> 50 мс", $"{run.Hitches}"));
            metrics.Margin = new Thickness(0,16,0,0);
            left.Children.Add(metrics);
            right.Children.Add(FramePlot(run, FrameAnalysis.Explain(run, sensors)));
        }
        else
        {
            bool measured = report != null;
            left.Children.Add(LabelText(running ? "Идёт запись" : measured ? "Замер датчиков" : "С чего начать", 22, "Text", true));
            left.Children.Add(LabelText(running ? "Датчики системы" : measured ? $"{report!.Label}   ·   {report.Start:HH:mm}" :
                "Проверьте игру до изменений", 14, "Sub", false, new Thickness(0,6,0,13)));
            var button = InlineAction(running || measured ? "Открыть разбор  →" : "Выбрать игру  →",
                () => { if (!running && !measured) choosingGame = prefs.Games.Count > 0; Navigate(7); });
            button.HorizontalAlignment = HorizontalAlignment.Left;
            left.Children.Add(button);
            string hint = running ? "Остановка записи сохранит отчёт в памяти. Игровой профиль продолжит работать." :
                measured ? "Откройте разбор, чтобы проверить показания датчиков и источник кадров." :
                "Сначала запишите одну игровую сцену. Повторите её с одним изменением и сравните плавность. Сама запись не меняет настройки Windows.";
            var note = Note(hint);
            note.FontSize = 16;
            note.LineHeight = 24;
            right.Children.Add(note);
            right.Children.Add(Horizontal(Btn(running ? "К записи" : "Запись и разбор", () => Navigate(7)), Btn("История и сравнение", () => Navigate(5))));
        }
        var panel = GlassTile(body);
        panel.MinHeight = 198;
        if (run != null && !running)
        {
            var jump = InlineAction("Разовая настройка  →", () => Navigate(8));
            jump.HorizontalAlignment = HorizontalAlignment.Left;
            jump.Margin = new Thickness(0,8,0,0);
            left.Children.Add(jump);
        }
        Add(panel);
    }

    StackPanel FramePlot(Benchmark run, SpikeReport diagnosis)
    {
        var stack = new StackPanel();
        var line = new Spark { Height = 74, Ink = BrushOf("Accent"), Margin = new Thickness(0,8,0,5) };
        line.Plot(run.Trace, run.Trace.Max() * 1.08);
        var times = new DockPanel();
        times.Children.Add(LabelText("Время кадра, мс", 14,"Sub"));
        var end = LabelText($"0  —  {run.Seconds:F1} с", 13,"Sub");
        end.HorizontalAlignment = HorizontalAlignment.Right;
        times.Children.Add(end);
        stack.Children.Add(times);
        stack.Children.Add(line);
        var explanation = LabelText(diagnosis.Summary, 14, "Sub");
        explanation.TextWrapping = TextWrapping.Wrap;
        var spikes = run.Spikes.Take(5).OrderBy(s => s.At).ToArray();
        if (spikes.Length > 0)
        {
            var tabs = new WrapPanel();
            void Select(int index)
            {
                explanation.Text = diagnosis.Details[index];
                line.Marker = spikes[index].At / run.Seconds;
                for (int i = 0; i < tabs.Children.Count; i++)
                    ((Button)tabs.Children[i]).Background = i == index ? BrushOf("Tint") : System.Windows.Media.Brushes.Transparent;
            }
            for (int i = 0; i < spikes.Length; i++)
            {
                int k = i;
                var b = Btn($"{spikes[i].At:F1} с", () => Select(k));
                b.Padding = new Thickness(10,4,10,4);
                b.Margin = new Thickness(0,0,6,6);
                b.ToolTip = diagnosis.Details[i];
                tabs.Children.Add(b);
            }
            line.Cursor = System.Windows.Input.Cursors.Hand;
            line.ToolTip = "Нажмите, чтобы открыть ближайший из отмеченных пиков";
            line.MouseLeftButtonDown += (_, e) =>
            {
                double time = e.GetPosition(line).X * run.Seconds / line.ActualWidth;
                Select(Enumerable.Range(0, spikes.Length).MinBy(i => Math.Abs(spikes[i].At - time)));
            };
            stack.Children.Add(tabs);
            Select(Array.IndexOf(spikes, run.Spikes[0]));
        }
        stack.Children.Add(explanation);
        return stack;
    }
}
