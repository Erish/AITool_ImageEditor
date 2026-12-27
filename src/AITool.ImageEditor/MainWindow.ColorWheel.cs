using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace AITool.ImageEditor;

/// <summary>
/// CLIP STUDIO PAINT style color wheel: a hue ring around a
/// saturation/value triangle that rotates with the hue. Dragging the ring
/// changes hue; dragging inside the triangle changes saturation and value.
/// The wheel edits the foreground color.
/// </summary>
public sealed partial class MainWindow
{
    private const int WheelSize = 224;
    private const double WheelCenter = WheelSize / 2.0;
    private const double WheelOuterRadius = 104;
    private const double WheelInnerRadius = 80;
    private const double WheelTriangleRadius = 76;

    private Canvas? _wheelCanvas;
    private WriteableBitmap? _wheelBitmap;
    private Ellipse? _hueMarker;
    private Ellipse? _svMarker;
    private double _wheelHue;
    private double _wheelSaturation;
    private double _wheelValue;
    private int _wheelDragMode; // 0 = none, 1 = hue ring, 2 = SV triangle

    private Canvas BuildColorWheel()
    {
        _wheelBitmap = new WriteableBitmap(WheelSize, WheelSize);
        var image = new Image
        {
            Source = _wheelBitmap,
            Width = WheelSize,
            Height = WheelSize,
            IsHitTestVisible = false,
        };
        _hueMarker = WheelMarker(14);
        _svMarker = WheelMarker(12);

        _wheelCanvas = new Canvas
        {
            Width = WheelSize,
            Height = WheelSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        AutomationProperties.SetName(_wheelCanvas, "カラーホイール（前景色）");
        ToolTipService.SetToolTip(_wheelCanvas, "カラーホイール: リングで色相、三角形で彩度/明度");
        _wheelCanvas.Children.Add(image);
        _wheelCanvas.Children.Add(_hueMarker);
        _wheelCanvas.Children.Add(_svMarker);
        _wheelCanvas.PointerPressed += OnWheelPointerPressed;
        _wheelCanvas.PointerMoved += OnWheelPointerMoved;
        _wheelCanvas.PointerReleased += OnWheelPointerReleased;
        _wheelCanvas.PointerCaptureLost += (_, _) => _wheelDragMode = 0;

        SyncColorWheelFromForeground();
        return _wheelCanvas;
    }

    private static Ellipse WheelMarker(double size) => new()
    {
        Width = size,
        Height = size,
        Stroke = new SolidColorBrush(Colors.White),
        StrokeThickness = 2,
        Fill = new SolidColorBrush(Colors.Transparent),
        IsHitTestVisible = false,
    };

    /// <summary>Called whenever the foreground color changes elsewhere.</summary>
    private void SyncColorWheelFromForeground()
    {
        if (_wheelCanvas is null) return;
        var (hue, saturation, value) = RgbToHsv(_fg);
        if (saturation > 0.001 && value > 0.001)
            _wheelHue = hue;
        _wheelSaturation = saturation;
        _wheelValue = value;
        RedrawColorWheel();
    }

    private void ApplyWheelColor()
    {
        _fg = HsvToColor(_wheelHue, _wheelSaturation, _wheelValue, _fg.A);
        UpdateColorSwatches();
    }

    private void OnWheelPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _root.Focus(FocusState.Programmatic);
        var pos = e.GetCurrentPoint(_wheelCanvas).Position;
        var dx = pos.X - WheelCenter;
        var dy = pos.Y - WheelCenter;
        var radius = Math.Sqrt(dx * dx + dy * dy);
        _wheelDragMode = radius >= WheelInnerRadius - 6 ? 1 : 2;
        _wheelCanvas!.CapturePointer(e.Pointer);
        UpdateWheelFromPointer(pos);
        e.Handled = true;
    }

    private void OnWheelPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_wheelDragMode == 0) return;
        UpdateWheelFromPointer(e.GetCurrentPoint(_wheelCanvas).Position);
        e.Handled = true;
    }

    private void OnWheelPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _wheelDragMode = 0;
        _wheelCanvas!.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void UpdateWheelFromPointer(Point pos)
    {
        if (_wheelDragMode == 1)
        {
            var degrees = Math.Atan2(pos.Y - WheelCenter, pos.X - WheelCenter) * 180 / Math.PI;
            _wheelHue = (degrees + 90 + 360) % 360;
        }
        else
        {
            var (a, b, c) = TriangleVertices();
            var (wa, wb, wc) = Barycentric(pos, a, b, c);
            wa = Math.Max(0, wa);
            wb = Math.Max(0, wb);
            wc = Math.Max(0, wc);
            var sum = wa + wb + wc;
            if (sum <= 0) return;
            wa /= sum;
            wb /= sum;
            _wheelValue = wa + wb;
            _wheelSaturation = _wheelValue > 0 ? wa / _wheelValue : 0;
        }
        ApplyWheelColor();
    }

    private (Point A, Point B, Point C) TriangleVertices()
    {
        Point Vertex(double hueOffset)
        {
            var angle = (_wheelHue + hueOffset - 90) * Math.PI / 180;
            return new Point(
                WheelCenter + WheelTriangleRadius * Math.Cos(angle),
                WheelCenter + WheelTriangleRadius * Math.Sin(angle));
        }
        // A = pure hue, B = white, C = black (CLIP STUDIO PAINT layout).
        return (Vertex(0), Vertex(120), Vertex(240));
    }

    private static (double Wa, double Wb, double Wc) Barycentric(Point p, Point a, Point b, Point c)
    {
        var denominator = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
        if (Math.Abs(denominator) < 0.0001) return (0, 0, 0);
        var wa = ((b.Y - c.Y) * (p.X - c.X) + (c.X - b.X) * (p.Y - c.Y)) / denominator;
        var wb = ((c.Y - a.Y) * (p.X - c.X) + (a.X - c.X) * (p.Y - c.Y)) / denominator;
        return (wa, wb, 1 - wa - wb);
    }

    private void RedrawColorWheel()
    {
        if (_wheelBitmap is null || _hueMarker is null || _svMarker is null) return;
        var (a, b, c) = TriangleVertices();
        var pixels = new byte[WheelSize * WheelSize * 4];

        for (var y = 0; y < WheelSize; y++)
        {
            for (var x = 0; x < WheelSize; x++)
            {
                var dx = x + 0.5 - WheelCenter;
                var dy = y + 0.5 - WheelCenter;
                var radius = Math.Sqrt(dx * dx + dy * dy);
                Color color;
                double alpha;
                if (radius >= WheelInnerRadius && radius <= WheelOuterRadius)
                {
                    var degrees = Math.Atan2(dy, dx) * 180 / Math.PI;
                    var hue = (degrees + 90 + 360) % 360;
                    color = HsvToColor(hue, 1, 1, 255);
                    alpha = Math.Min(1, Math.Min(radius - WheelInnerRadius,
                        WheelOuterRadius - radius) + 0.5);
                }
                else if (radius < WheelInnerRadius)
                {
                    var (wa, wb, wc) = Barycentric(new Point(x + 0.5, y + 0.5), a, b, c);
                    if (wa < -0.01 || wb < -0.01 || wc < -0.01) continue;
                    var value = Math.Clamp(wa + wb, 0, 1);
                    var saturation = value > 0 ? Math.Clamp(wa / value, 0, 1) : 0;
                    color = HsvToColor(_wheelHue, saturation, value, 255);
                    alpha = Math.Min(1, (Math.Min(wa, Math.Min(wb, wc)) + 0.01) * 80);
                }
                else
                {
                    continue;
                }

                var i = (y * WheelSize + x) * 4;
                pixels[i] = color.B;
                pixels[i + 1] = color.G;
                pixels[i + 2] = color.R;
                pixels[i + 3] = (byte)Math.Clamp(alpha * 255, 0, 255);
            }
        }

        using (var stream = _wheelBitmap.PixelBuffer.AsStream())
        {
            stream.Position = 0;
            stream.Write(pixels, 0, pixels.Length);
        }
        _wheelBitmap.Invalidate();

        var hueAngle = (_wheelHue - 90) * Math.PI / 180;
        var ringRadius = (WheelInnerRadius + WheelOuterRadius) / 2;
        Canvas.SetLeft(_hueMarker,
            WheelCenter + ringRadius * Math.Cos(hueAngle) - _hueMarker.Width / 2);
        Canvas.SetTop(_hueMarker,
            WheelCenter + ringRadius * Math.Sin(hueAngle) - _hueMarker.Height / 2);

        var wa2 = _wheelSaturation * _wheelValue;
        var wb2 = (1 - _wheelSaturation) * _wheelValue;
        var wc2 = 1 - _wheelValue;
        Canvas.SetLeft(_svMarker,
            wa2 * a.X + wb2 * b.X + wc2 * c.X - _svMarker.Width / 2);
        Canvas.SetTop(_svMarker,
            wa2 * a.Y + wb2 * b.Y + wc2 * c.Y - _svMarker.Height / 2);
    }

    // ---------- HSV conversion ----------

    private static (double Hue, double Saturation, double Value) RgbToHsv(Color color)
    {
        var r = color.R / 255.0;
        var g = color.G / 255.0;
        var b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        var hue = 0.0;
        if (delta > 0)
        {
            if (max == r) hue = 60 * (((g - b) / delta) % 6);
            else if (max == g) hue = 60 * ((b - r) / delta + 2);
            else hue = 60 * ((r - g) / delta + 4);
        }
        return ((hue + 360) % 360, max == 0 ? 0 : delta / max, max);
    }

    private static Color HsvToColor(double hue, double saturation, double value, byte alpha)
    {
        var c = value * saturation;
        var x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
        var m = value - c;
        var (r, g, b) = hue switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromArgb(alpha,
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }
}
