using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Diagnostics;
using System.Windows.Automation;

namespace WinBest;

public partial class MainWindow
{
    Brush BrushOf(string key) => (Brush)FindResource(key);
    void Add(UIElement element) => Page.Children.Add(element);
    TextBlock LabelText(string text, double size = 14, string color = "Text", bool bold = false, Thickness margin = default)
        => new() { Text = text, FontSize = size, Foreground = BrushOf(color), Margin = margin,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
    TextBlock Glyph(string glyph, double size = 18, string color = "Accent")
    {
        var t = LabelText(glyph, size, color);
        t.FontFamily = new FontFamily("Segoe Fluent Icons"); t.HorizontalAlignment = HorizontalAlignment.Center;
        return t;
    }
    TextBlock Note(string text)
    {
        var t = LabelText(text, 14, "Sub", false, new Thickness(0, 0, 0, 17));
        t.TextWrapping = TextWrapping.Wrap;
        t.LineHeight = 21;
        return t;
    }
    Button Btn(string label, Action click, bool primary = false)
    {
        var button = new Button { Content = label, VerticalAlignment = VerticalAlignment.Center };
        if (primary) { button.Background = BrushOf("Primary"); button.BorderBrush = BrushOf("Edge"); }
        button.Click += (_, _) => { try { click(); } catch (Exception ex) { Error(ex); } };
        return button;
    }
    CheckBox Toggle(string title, bool value, Action<bool> changed)
    {
        var check = new CheckBox { IsChecked = value, VerticalAlignment = VerticalAlignment.Center, ToolTip = title };
        AutomationProperties.SetName(check, title);
        check.Click += (_, _) => changed(check.IsChecked == true);
        return check;
    }
    Border Card(UIElement element, int pad = 17, int bottom = 10) => new()
    {
        Background = BrushOf("Panel"), BorderBrush = BrushOf("Line"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(18), Padding = new Thickness(pad), Margin = new Thickness(0, 0, 0, bottom), Child = element
    };
    DockPanel Section(string title, string? action = null, Action? click = null)
    {
        var box = new DockPanel { Margin = new Thickness(0, 10, 0, 13) };
        if (action != null && click != null)
        {
            var b = Btn(action, click);
            b.Foreground = BrushOf("Accent");
            b.Background = Brushes.Transparent;
            b.BorderBrush = Brushes.Transparent;
            b.FontSize = 13;
            b.Padding = new Thickness(8, 4, 2, 4);
            DockPanel.SetDock(b, Dock.Right);
            box.Children.Add(b);
        }
        box.Children.Add(LabelText(title, 19, "Text", true));
        Add(box);
        return box;
    }
    DockPanel Row(string title, string detail, FrameworkElement? control = null, string? icon = null)
        => Row(LabelText(title, 15, "Text", true), detail, control, icon);
    DockPanel Row(TextBlock name, string detail, FrameworkElement? control = null, string? icon = null)
    {
        var panel = new DockPanel();
        if (control != null)
        {
            control.Margin = new Thickness(16, 0, 0, 0);
            DockPanel.SetDock(control, Dock.Right); panel.Children.Add(control);
        }
        if (icon != null)
        {
            var tile = new Border { Background = BrushOf("Tint"), Child = Glyph(icon), Width = 38, Height = 38,
                CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 14, 0) };
            panel.Children.Add(tile);
        }
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        name.ToolTip = name.Text;
        labels.Children.Add(name);
        if (!string.IsNullOrEmpty(detail))
        {
            var t = LabelText(detail, 13, "Sub", false, new Thickness(0, 3, 0, 0));
            t.TextWrapping = TextWrapping.Wrap;
            labels.Children.Add(t);
        }
        panel.Children.Add(labels);
        return panel;
    }
    StackPanel Horizontal(params FrameworkElement[] elements)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var e in elements)
        {
            if (panel.Children.Count > 0) e.Margin = new Thickness(10, 0, 0, 0);
            panel.Children.Add(e);
        }
        return panel;
    }
    Grid Columns(params FrameworkElement[] elements)
    {
        var g = new Grid();
        for (int i = 0; i < elements.Length; i++)
        {
            if (i != 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(elements[i], i * 2); g.Children.Add(elements[i]);
        }
        return g;
    }
    Button Settings(string uri, string label = "Открыть  ↗") =>
        Btn(label, () => Process.Start(new ProcessStartInfo("ms-settings:" + uri) { UseShellExecute = true }));
}

public sealed class Spark : FrameworkElement
{
    double[] data = [];
    double limit;
    double? marker;
    public double? Marker { get => marker; set { marker = value; InvalidateVisual(); } }
    public Brush Ink { get; set; } = Brushes.White;
    public void Plot(IEnumerable<double> points, double max = 100)
    {
        data = points.ToArray(); limit = max;
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        if (data.Length < 2) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        Point P(int n) => new(ActualWidth * n / (data.Length - 1), 2 + (ActualHeight - 4) * (1 - Math.Clamp(data[n] / limit, 0, 1)));
        var points = Enumerable.Range(1, data.Length - 1).Select(P).ToArray();
        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(P(0), true, false);
            ctx.PolyLineTo(points, true, true);
            ctx.LineTo(new Point(ActualWidth, ActualHeight), false, false);
            ctx.LineTo(new Point(0, ActualHeight), false, false);
        }
        var color = ((SolidColorBrush)Ink).Color;
        dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(60, color.R, color.G, color.B), Colors.Transparent, 90), new Pen(Ink, 1.8), area);
        if (Marker is double fraction)
        {
            double x = ActualWidth * fraction;
            var point = P((int)Math.Round(fraction * (data.Length - 1)));
            dc.DrawLine(new Pen(Ink, 1), new Point(x, 0), new Point(x, ActualHeight));
            dc.DrawEllipse(Brushes.White, new Pen(Ink, 2), new Point(x, point.Y), 4, 4);
        }
    }
}
