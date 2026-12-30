using System.Windows;
using System.Windows.Controls;

namespace WinBest;

public partial class MainWindow
{
    void StatusMetrics()
    {
        var cpu = LabelText("—", 27, "Text", true);
        var ram = LabelText("—", 27, "Text", true);
        var count = LabelText("—", 27, "Text", true);
        var usage = LabelText("", 13, "Sub");
        var power = LabelText("", 13, "Sub");
        var cpuGraph = new Spark { Ink = BrushOf("Accent"), Width = 96, Height = 39 };
        var ramGraph = new Spark { Ink = BrushOf("Green"), Width = 96, Height = 39 };
        Border Metric(string label, string icon, TextBlock value, TextBlock detail, Spark? graph)
        {
            var stack = new StackPanel();
            stack.Children.Add(Horizontal(Glyph(icon, 16, label == "Память" ? "Green" : "Accent"), LabelText(label, 14, "Sub", true)));
            var middle = new DockPanel { Margin = new Thickness(0, 8, 0, 7) };
            if (graph != null) { DockPanel.SetDock(graph, Dock.Right); middle.Children.Add(graph); }
            middle.Children.Add(value); stack.Children.Add(middle); stack.Children.Add(detail);
            return Card(stack);
        }
        var chip = LabelText(PcMonitor.Processor, 13, "Sub");
        Add(Columns(Metric("Процессор", "\uE950", cpu, chip, cpuGraph),
            Metric("Память", "\uE964", ram, usage, ramGraph), Metric("Процессы", "\uE9D2", count, power, null)));
        update = s => {
            cpu.Text = s.Cpu.HasValue ? $"{s.Cpu:F0}%" : "…";
            ram.Text = $"{s.Ram:F0}%"; usage.Text = $"{s.Used:F1} из {s.Total:F1} ГиБ";
            count.Text = s.Processes.ToString(); power.Text = "Питание  ·  " + s.Power;
            cpuGraph.Plot(cpuHistory); ramGraph.Plot(ramHistory);
        };
    }
}
