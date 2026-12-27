namespace AITool.ImageEditor.Core;

/// <summary>
/// Filters applied to the active layer, clipped to the selection rectangle
/// when one is set. Transparent pixels keep their alpha.
/// </summary>
public static class Filters
{
    private static RectI ClipLocal(Document doc)
    {
        var layer = doc.ActiveLayer;
        var bounds = new RectI(0, 0, layer.Width, layer.Height);
        if (doc.Selection is not { } sel) return bounds;
        var local = new RectI(sel.X - layer.OffsetX, sel.Y - layer.OffsetY, sel.Width, sel.Height);
        return local.Intersect(bounds);
    }

    private static void PerPixel(Document doc, Func<Rgba, Rgba> transform)
    {
        var layer = doc.ActiveLayer;
        var clip = ClipLocal(doc);
        for (var y = clip.Y; y < clip.Bottom; y++)
        for (var x = clip.X; x < clip.Right; x++)
        {
            var p = layer.GetPixel(x, y);
            if (p.A == 0) continue;
            var result = transform(p);
            layer.SetPixel(x, y, result with { A = p.A });
        }
    }

    public static void Invert(Document doc) =>
        PerPixel(doc, p => new Rgba((byte)(255 - p.R), (byte)(255 - p.G), (byte)(255 - p.B), p.A));

    public static void Grayscale(Document doc) => PerPixel(doc, p =>
    {
        var v = (byte)Math.Round(0.299 * p.R + 0.587 * p.G + 0.114 * p.B);
        return new Rgba(v, v, v, p.A);
    });

    public static void Sepia(Document doc) => PerPixel(doc, p => new Rgba(
        ClampByte(0.393 * p.R + 0.769 * p.G + 0.189 * p.B),
        ClampByte(0.349 * p.R + 0.686 * p.G + 0.168 * p.B),
        ClampByte(0.272 * p.R + 0.534 * p.G + 0.131 * p.B),
        p.A));

    /// <param name="brightness">-1..1</param>
    /// <param name="contrast">-1..1</param>
    public static void BrightnessContrast(Document doc, double brightness, double contrast)
    {
        var factor = (1 + contrast) / Math.Max(0.001, 1 - contrast);
        byte Adjust(byte v)
        {
            var value = v / 255.0 + brightness;
            value = (value - 0.5) * factor + 0.5;
            return ClampByte(value * 255);
        }
        PerPixel(doc, p => new Rgba(Adjust(p.R), Adjust(p.G), Adjust(p.B), p.A));
    }

    /// <param name="hueDegrees">-180..180</param>
    /// <param name="saturation">-1..1 (relative)</param>
    /// <param name="lightness">-1..1 (relative)</param>
    public static void HueSaturation(Document doc, double hueDegrees, double saturation, double lightness)
    {
        PerPixel(doc, p =>
        {
            var (h, s, l) = RgbToHsl(p.R, p.G, p.B);
            h = (h + hueDegrees % 360 + 360) % 360;
            s = Math.Clamp(s * (1 + saturation), 0, 1);
            l = Math.Clamp(l + lightness * (lightness > 0 ? 1 - l : l), 0, 1);
            var (r, g, b) = HslToRgb(h, s, l);
            return new Rgba(r, g, b, p.A);
        });
    }

    /// <summary>Separable box blur. Radius in pixels.</summary>
    public static void Blur(Document doc, int radius)
    {
        if (radius < 1) return;
        var layer = doc.ActiveLayer;
        var clip = ClipLocal(doc);
        var src = (byte[])layer.Pixels.Clone();
        var tmp = new byte[src.Length];

        // Horizontal pass.
        for (var y = 0; y < layer.Height; y++)
        for (var x = 0; x < layer.Width; x++)
        {
            var x0 = Math.Max(0, x - radius);
            var x1 = Math.Min(layer.Width - 1, x + radius);
            for (var c = 0; c < 4; c++)
            {
                var sum = 0;
                for (var sx = x0; sx <= x1; sx++)
                    sum += src[(y * layer.Width + sx) * 4 + c];
                tmp[(y * layer.Width + x) * 4 + c] = (byte)Math.Round((double)sum / (x1 - x0 + 1));
            }
        }
        // Vertical pass into the clipped region.
        for (var y = clip.Y; y < clip.Bottom; y++)
        for (var x = clip.X; x < clip.Right; x++)
        {
            var y0 = Math.Max(0, y - radius);
            var y1 = Math.Min(layer.Height - 1, y + radius);
            for (var c = 0; c < 4; c++)
            {
                var sum = 0;
                for (var sy = y0; sy <= y1; sy++)
                    sum += tmp[(sy * layer.Width + x) * 4 + c];
                layer.Pixels[(y * layer.Width + x) * 4 + c] =
                    (byte)Math.Round((double)sum / (y1 - y0 + 1));
            }
        }
    }

    /// <summary>3x3 sharpening kernel, amount 0..2.</summary>
    public static void Sharpen(Document doc, double amount = 1.0)
    {
        var layer = doc.ActiveLayer;
        var clip = ClipLocal(doc);
        var src = (byte[])layer.Pixels.Clone();
        for (var y = clip.Y; y < clip.Bottom; y++)
        for (var x = clip.X; x < clip.Right; x++)
        {
            var i = (y * layer.Width + x) * 4;
            if (src[i + 3] == 0) continue;
            for (var c = 0; c < 3; c++)
            {
                double Neighbour(int nx, int ny)
                {
                    nx = Math.Clamp(nx, 0, layer.Width - 1);
                    ny = Math.Clamp(ny, 0, layer.Height - 1);
                    return src[(ny * layer.Width + nx) * 4 + c];
                }
                var value = src[i + c] * (1 + 4 * amount) - amount *
                    (Neighbour(x - 1, y) + Neighbour(x + 1, y) +
                     Neighbour(x, y - 1) + Neighbour(x, y + 1));
                layer.Pixels[i + c] = ClampByte(value);
            }
        }
    }

    private static byte ClampByte(double value) =>
        (byte)Math.Clamp(Math.Round(value), 0, 255);

    private static (double H, double S, double L) RgbToHsl(byte r8, byte g8, byte b8)
    {
        var r = r8 / 255.0;
        var g = g8 / 255.0;
        var b = b8 / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        if (Math.Abs(max - min) < 1e-9) return (0, 0, l);
        var d = max - min;
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        var h = max == r ? (g - b) / d + (g < b ? 6 : 0)
            : max == g ? (b - r) / d + 2
            : (r - g) / d + 4;
        return (h * 60, s, l);
    }

    private static (byte R, byte G, byte B) HslToRgb(double h, double s, double l)
    {
        if (s <= 0)
        {
            var v = ClampByte(l * 255);
            return (v, v, v);
        }
        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        double Channel(double t)
        {
            t = (t % 1 + 1) % 1;
            return t < 1.0 / 6 ? p + (q - p) * 6 * t
                : t < 0.5 ? q
                : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6
                : p;
        }
        var hk = h / 360;
        return (ClampByte(Channel(hk + 1.0 / 3) * 255),
                ClampByte(Channel(hk) * 255),
                ClampByte(Channel(hk - 1.0 / 3) * 255));
    }
}
