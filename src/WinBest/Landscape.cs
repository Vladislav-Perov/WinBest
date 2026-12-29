using System.Windows;
using System.Windows.Media;

namespace WinBest;

// Static artwork. WPF keeps the drawing until its size changes.
public sealed class Landscape : FrameworkElement
{
    static Color C(string value) => (Color)ColorConverter.ConvertFromString(value);
    static SolidColorBrush Ink(string value) => new(C(value));
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), 16, 16));
        dc.PushTransform(new ScaleTransform(ActualWidth / 850, ActualHeight / 206));
        var sky = new LinearGradientBrush(C("#491B34"), C("#FD786F"), 88);
        sky.GradientStops.Add(new GradientStop(C("#B33852"), .48));
        dc.DrawRectangle(sky, null, new Rect(0, 0, 850, 206));
        var rng = new Random(136);
        for (int i = 0; i < 140; i++)
        {
            double r = .3 + rng.NextDouble() * .65;
            dc.DrawEllipse(Ink("#70FFE8CA"), null, new Point(rng.Next(260, 850), rng.Next(0, 100)), r, r);
        }
        var center = new Point(650, 89);
        for (int r = 62; r <= 158; r += 25)
            dc.DrawEllipse(Ink("#0DFFCA99"), null, center, r, r);
        dc.DrawEllipse(new LinearGradientBrush(C("#FFF1D1"), C("#FF8C76"), 90), null, center, 49, 49);
        void Shape(string color, string d) => dc.DrawGeometry(Ink(color), null, Geometry.Parse(d));
        Shape("#63FFA891", "M480,76 L543,74 572,77 617,78 506,79 Z M650,65 L725,62 766,64 738,65 Z M564,94 L603,92 629,95 Z");
        Shape("#AC394F","M0,135 L351,107 400,130 492,95 544,116 584,95 604,106 625,97 686,129 728,101 778,112 850,83 V206 H0 Z");
        Shape("#862D47","M0,189 L348,131 399,138 468,110 490,113 525,85 558,106 572,109 639,146 677,133 727,108 744,112 808,71 850,97 V206 H0 Z");
        Shape("#DC5862","M525,85 L558,106 572,109 639,146 580,120 576,122 540,101 548,111 513,100 Z M808,71 L801,87 775,91 749,111 Z");
        Shape("#582039","M0,112 L340,75 413,98 448,83 497,123 533,133 563,152 642,161 698,134 709,135 775,105 787,108 850,75 V206 H0 Z");
        Shape("#33182B","M0,150 L366,110 441,129 496,154 559,165 619,187 657,172 693,171 772,136 808,128 850,111 V206 H0 Z");
        var tree = Geometry.Parse("M0,0 L-2,7 -1,7 -4,14 -2,14 -6,21 -1,20 -1,24 1,24 1,20 6,21 2,14 4,14 1,7 2,7 Z");
        var dark = Ink("#241421");
        for (int x = 340; x < 870; x += 3)
        {
            double y = 206 - Math.Pow(Math.Abs(x - 605) / 255d, 1.65) * 55 + Math.Sin(x / 23d) * 4;
            double h = (rng.NextDouble() * .98 + .23) * (.36 + Math.Abs(x - 605) / 151d);
            dc.DrawRectangle(dark, null, new Rect(x, y, 4, 225-y));
            dc.PushTransform(new TranslateTransform(x, y - h * 19));
            dc.PushTransform(new ScaleTransform(h * .74, h));
            dc.DrawGeometry(dark, null, tree);
            dc.Pop(); dc.Pop();
        }
        Shape("#511C31","M567,61 Q574,60 576,64 Q580,60 585,61 Q578,62 576,67 Q573,62 567,61 M590,53 Q594,52 597,55 Q600,52 604,53 Q599,54 597,57 Z");
        var veil = new LinearGradientBrush(C("#291820"), C("#00291820"), 0);
        veil.GradientStops.Add(new GradientStop(C("#F92F1924"), .29));
        veil.GradientStops.Add(new GradientStop(C("#992F1924"), .48));
        veil.GradientStops.Add(new GradientStop(C("#002F1924"), .71));
        dc.DrawRectangle(veil, null, new Rect(0, 0, 850, 206));
        dc.Pop(); dc.Pop();
    }
}
