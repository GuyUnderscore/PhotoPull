using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PhotoPull;

/// Card/button surface. With "Liquid Bubbles" on it gets a glassy look on the cheap: a top sheen,
/// a light rim, and a soft highlight that follows the pointer. Plain 2D drawing, no blur, so it's light on the GPU.
public sealed class GlassCard : Border
{
    static bool _liquid;
    static readonly List<WeakReference<GlassCard>> Instances = new();

    public static bool LiquidEnabled
    {
        get => _liquid;
        set
        {
            _liquid = value;
            foreach (var weak in Instances.ToArray())
                if (weak.TryGetTarget(out var card)) card.InvalidateVisual();
        }
    }

    Point? _pointer;

    static readonly Brush Sheen = Freeze(new LinearGradientBrush(
        new GradientStopCollection { new(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF), 0), new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.55) },
        new Point(0, 0), new Point(0, 1)));
    static readonly Pen Rim = new(Freeze(new LinearGradientBrush(
        new GradientStopCollection { new(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF), 0), new(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), 0.5), new(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF), 1) },
        new Point(0, 0), new Point(0.3, 1))), 1);

    static GlassCard() => Rim.Freeze();

    public GlassCard() => Instances.Add(new WeakReference<GlassCard>(this));

    static Brush Freeze(Brush b) { b.Freeze(); return b; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_liquid) return;
        _pointer = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _pointer = null;
        if (_liquid) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (!_liquid || ActualWidth < 4 || ActualHeight < 4) return;

        double r = Math.Min(CornerRadius.TopLeft, Math.Min(ActualWidth, ActualHeight) / 2);
        var rect = new Rect(0.5, 0.5, ActualWidth - 1, ActualHeight - 1);
        var shape = new RectangleGeometry(rect, r, r);
        dc.PushClip(shape);

        dc.DrawRectangle(Sheen, null, new Rect(0, 0, ActualWidth, Math.Min(ActualHeight, 120)));

        if (_pointer is { } p)
        {
            double size = Math.Max(ActualWidth, ActualHeight) * 0.9;
            var spot = new RadialGradientBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF))
            {
                Center = new Point(p.X / ActualWidth, p.Y / ActualHeight),
                GradientOrigin = new Point(p.X / ActualWidth, p.Y / ActualHeight),
                RadiusX = size / ActualWidth / 2,
                RadiusY = size / ActualHeight / 2,
            };
            dc.DrawRectangle(spot, null, new Rect(0, 0, ActualWidth, ActualHeight));
        }

        dc.Pop();
        dc.DrawRoundedRectangle(null, Rim, rect, r, r);
    }
}
