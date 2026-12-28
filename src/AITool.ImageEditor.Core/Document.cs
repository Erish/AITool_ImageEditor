namespace AITool.ImageEditor.Core;

/// <summary>Straight-alpha RGBA color. Pixel buffers store BGRA byte order.</summary>
public readonly record struct Rgba(byte R, byte G, byte B, byte A)
{
    public static Rgba Black => new(0, 0, 0, 255);
    public static Rgba White => new(255, 255, 255, 255);
    public static Rgba Transparent => new(0, 0, 0, 0);
}

public enum BlendMode
{
    Normal,
    Multiply,
    Screen,
    Overlay,
    Darken,
    Lighten,
}

/// <summary>Axis-aligned rectangle in document coordinates.</summary>
public readonly record struct RectI(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;

    public static RectI FromCorners(int x1, int y1, int x2, int y2)
    {
        var x = Math.Min(x1, x2);
        var y = Math.Min(y1, y2);
        return new RectI(x, y, Math.Abs(x2 - x1), Math.Abs(y2 - y1));
    }

    public RectI Intersect(RectI other)
    {
        var x = Math.Max(X, other.X);
        var y = Math.Max(Y, other.Y);
        var right = Math.Min(Right, other.Right);
        var bottom = Math.Min(Bottom, other.Bottom);
        return right <= x || bottom <= y
            ? new RectI(0, 0, 0, 0)
            : new RectI(x, y, right - x, bottom - y);
    }
}

/// <summary>
/// One layer: its own BGRA pixel buffer (straight alpha) placed at
/// (<see cref="OffsetX"/>, <see cref="OffsetY"/>) in document coordinates.
/// </summary>
public sealed class Layer
{
    public Layer(string name, int width, int height)
    {
        Name = name;
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Pixels = new byte[Width * Height * 4];
    }

    public string Name { get; set; }
    public bool Visible { get; set; } = true;
    public double Opacity { get; set; } = 1.0;
    public BlendMode Blend { get; set; } = BlendMode.Normal;
    public int Width { get; set; }
    public int Height { get; set; }
    public int OffsetX { get; set; }
    public int OffsetY { get; set; }

    /// <summary>BGRA, straight alpha, row-major, no padding.</summary>
    public byte[] Pixels { get; set; }

    public Layer Clone() => new(Name, Width, Height)
    {
        Visible = Visible,
        Opacity = Opacity,
        Blend = Blend,
        OffsetX = OffsetX,
        OffsetY = OffsetY,
        Pixels = (byte[])Pixels.Clone(),
    };

    public void Fill(Rgba color)
    {
        for (var i = 0; i < Pixels.Length; i += 4)
        {
            Pixels[i] = color.B;
            Pixels[i + 1] = color.G;
            Pixels[i + 2] = color.R;
            Pixels[i + 3] = color.A;
        }
    }

    public Rgba GetPixel(int x, int y)
    {
        var i = (y * Width + x) * 4;
        return new Rgba(Pixels[i + 2], Pixels[i + 1], Pixels[i], Pixels[i + 3]);
    }

    public void SetPixel(int x, int y, Rgba color)
    {
        var i = (y * Width + x) * 4;
        Pixels[i] = color.B;
        Pixels[i + 1] = color.G;
        Pixels[i + 2] = color.R;
        Pixels[i + 3] = color.A;
    }
}

/// <summary>
/// A layered image document. Layers are stored bottom-first; the last layer
/// is the topmost. All painting coordinates are document coordinates.
/// </summary>
public sealed class Document
{
    public Document(int width, int height)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
    }

    public int Width { get; set; }
    public int Height { get; set; }
    public List<Layer> Layers { get; } = new();
    public int ActiveIndex { get; set; }
    public RectI? Selection { get; set; }

    public Layer ActiveLayer => Layers[Math.Clamp(ActiveIndex, 0, Layers.Count - 1)];

    public static Document CreateBlank(int width, int height, Rgba background)
    {
        var doc = new Document(width, height);
        var layer = new Layer("背景", width, height);
        layer.Fill(background);
        doc.Layers.Add(layer);
        doc.ActiveIndex = 0;
        return doc;
    }

    public static Document FromPixels(int width, int height, byte[] bgra, string layerName)
    {
        var doc = new Document(width, height);
        var layer = new Layer(layerName, width, height) { Pixels = bgra };
        doc.Layers.Add(layer);
        return doc;
    }

    public Layer AddLayer(string name)
    {
        var layer = new Layer(name, Width, Height);
        Layers.Insert(ActiveIndex + 1, layer);
        ActiveIndex++;
        return layer;
    }

    public Layer DuplicateActiveLayer()
    {
        var copy = ActiveLayer.Clone();
        copy.Name += " のコピー";
        Layers.Insert(ActiveIndex + 1, copy);
        ActiveIndex++;
        return copy;
    }

    public bool DeleteActiveLayer()
    {
        if (Layers.Count <= 1) return false;
        Layers.RemoveAt(ActiveIndex);
        ActiveIndex = Math.Clamp(ActiveIndex, 0, Layers.Count - 1);
        return true;
    }

    /// <summary>Moves the active layer one step toward the top (+1) or bottom (-1).</summary>
    public bool MoveActiveLayer(int direction)
    {
        var target = ActiveIndex + direction;
        if (target < 0 || target >= Layers.Count) return false;
        (Layers[ActiveIndex], Layers[target]) = (Layers[target], Layers[ActiveIndex]);
        ActiveIndex = target;
        return true;
    }

    /// <summary>
    /// Moves a layer to a new index (0 = bottom), keeping the active layer
    /// pointing at the same layer. Returns false when nothing changed.
    /// </summary>
    public bool MoveLayer(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= Layers.Count) return false;
        toIndex = Math.Clamp(toIndex, 0, Layers.Count - 1);
        if (fromIndex == toIndex) return false;
        var active = ActiveLayer;
        var layer = Layers[fromIndex];
        Layers.RemoveAt(fromIndex);
        Layers.Insert(toIndex, layer);
        ActiveIndex = Layers.IndexOf(active);
        return true;
    }

    /// <summary>Merges the active layer into the one below it.</summary>
    public bool MergeDown()
    {
        if (ActiveIndex <= 0) return false;
        var below = Layers[ActiveIndex - 1];
        var merged = CompositeLayers(new[] { below, ActiveLayer });
        var layer = new Layer(below.Name, Width, Height) { Pixels = merged };
        Layers.RemoveRange(ActiveIndex - 1, 2);
        Layers.Insert(ActiveIndex - 1, layer);
        ActiveIndex--;
        return true;
    }

    public void Flatten()
    {
        var pixels = Composite();
        Layers.Clear();
        Layers.Add(new Layer("背景", Width, Height) { Pixels = pixels });
        ActiveIndex = 0;
    }

    /// <summary>
    /// Composites all visible layers into a BGRA buffer. With
    /// <paramref name="checkerboard"/> the result is blended over a
    /// transparency checkerboard for display.
    /// </summary>
    public byte[] Composite(bool checkerboard = false) =>
        CompositeLayers(Layers.Where(l => l.Visible), checkerboard);

    private byte[] CompositeLayers(IEnumerable<Layer> layers, bool checkerboard = false)
    {
        var dst = new byte[Width * Height * 4];
        if (checkerboard)
        {
            for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
            {
                var i = (y * Width + x) * 4;
                var shade = (byte)(((x >> 4) + (y >> 4)) % 2 == 0 ? 255 : 204);
                dst[i] = dst[i + 1] = dst[i + 2] = shade;
                dst[i + 3] = 255;
            }
        }

        foreach (var layer in layers)
        {
            var clip = new RectI(layer.OffsetX, layer.OffsetY, layer.Width, layer.Height)
                .Intersect(new RectI(0, 0, Width, Height));
            if (clip.IsEmpty) continue;
            var opacity = Math.Clamp(layer.Opacity, 0, 1);
            if (opacity <= 0) continue;

            for (var y = clip.Y; y < clip.Bottom; y++)
            {
                var srcRow = ((y - layer.OffsetY) * layer.Width - layer.OffsetX) * 4;
                var dstRow = y * Width * 4;
                for (var x = clip.X; x < clip.Right; x++)
                {
                    var si = srcRow + x * 4;
                    var sa = layer.Pixels[si + 3] / 255.0 * opacity;
                    if (sa <= 0) continue;
                    BlendPixel(dst, dstRow + x * 4,
                        layer.Pixels[si + 2] / 255.0,
                        layer.Pixels[si + 1] / 255.0,
                        layer.Pixels[si] / 255.0,
                        sa, layer.Blend);
                }
            }
        }
        return dst;
    }

    internal static void BlendPixel(byte[] dst, int di, double sr, double sg, double sb,
        double sa, BlendMode mode)
    {
        var da = dst[di + 3] / 255.0;
        var outA = sa + da * (1 - sa);
        if (outA <= 0)
        {
            dst[di] = dst[di + 1] = dst[di + 2] = dst[di + 3] = 0;
            return;
        }

        double Channel(double dc, double sc)
        {
            var blended = mode switch
            {
                BlendMode.Multiply => dc * sc,
                BlendMode.Screen => 1 - (1 - dc) * (1 - sc),
                BlendMode.Overlay => dc < 0.5 ? 2 * dc * sc : 1 - 2 * (1 - dc) * (1 - sc),
                BlendMode.Darken => Math.Min(dc, sc),
                BlendMode.Lighten => Math.Max(dc, sc),
                _ => sc,
            };
            return (sa * (1 - da) * sc + sa * da * blended + (1 - sa) * da * dc) / outA;
        }

        dst[di + 2] = ToByte(Channel(dst[di + 2] / 255.0, sr));
        dst[di + 1] = ToByte(Channel(dst[di + 1] / 255.0, sg));
        dst[di] = ToByte(Channel(dst[di] / 255.0, sb));
        dst[di + 3] = ToByte(outA);
    }

    internal static byte ToByte(double value) =>
        (byte)Math.Clamp(Math.Round(value * 255), 0, 255);

    /// <summary>Composited color at a document position (for the eyedropper).</summary>
    public Rgba GetCompositePixel(int x, int y)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height) return Rgba.Transparent;
        var dst = new byte[4];
        foreach (var layer in Layers)
        {
            if (!layer.Visible) continue;
            var lx = x - layer.OffsetX;
            var ly = y - layer.OffsetY;
            if (lx < 0 || ly < 0 || lx >= layer.Width || ly >= layer.Height) continue;
            var p = layer.GetPixel(lx, ly);
            var sa = p.A / 255.0 * Math.Clamp(layer.Opacity, 0, 1);
            if (sa <= 0) continue;
            BlendPixel(dst, 0, p.R / 255.0, p.G / 255.0, p.B / 255.0, sa, layer.Blend);
        }
        return new Rgba(dst[2], dst[1], dst[0], dst[3]);
    }

    /// <summary>Expands a layer to a full-canvas buffer at its offset.</summary>
    public byte[] LayerToCanvas(Layer layer)
    {
        var canvas = new byte[Width * Height * 4];
        var clip = new RectI(layer.OffsetX, layer.OffsetY, layer.Width, layer.Height)
            .Intersect(new RectI(0, 0, Width, Height));
        for (var y = clip.Y; y < clip.Bottom; y++)
        {
            var src = ((y - layer.OffsetY) * layer.Width + (clip.X - layer.OffsetX)) * 4;
            var dst = (y * Width + clip.X) * 4;
            Array.Copy(layer.Pixels, src, canvas, dst, clip.Width * 4);
        }
        return canvas;
    }

    private void ReplaceLayersWithCanvas(Func<byte[], int, int, byte[]> transform,
        int newWidth, int newHeight)
    {
        foreach (var layer in Layers)
        {
            layer.Pixels = transform(LayerToCanvas(layer), Width, Height);
            layer.Width = newWidth;
            layer.Height = newHeight;
            layer.OffsetX = 0;
            layer.OffsetY = 0;
        }
        Width = newWidth;
        Height = newHeight;
        Selection = null;
    }

    /// <summary>Scales the whole image (all layers) with bilinear sampling.</summary>
    public void ResizeImage(int newWidth, int newHeight)
    {
        newWidth = Math.Max(1, newWidth);
        newHeight = Math.Max(1, newHeight);
        ReplaceLayersWithCanvas((src, w, h) => ScaleBilinear(src, w, h, newWidth, newHeight),
            newWidth, newHeight);
    }

    /// <summary>Changes the canvas size, keeping content centered.</summary>
    public void ResizeCanvas(int newWidth, int newHeight)
    {
        newWidth = Math.Max(1, newWidth);
        newHeight = Math.Max(1, newHeight);
        var dx = (newWidth - Width) / 2;
        var dy = (newHeight - Height) / 2;
        foreach (var layer in Layers)
        {
            layer.OffsetX += dx;
            layer.OffsetY += dy;
        }
        Width = newWidth;
        Height = newHeight;
        Selection = null;
    }

    public void Crop(RectI rect)
    {
        rect = rect.Intersect(new RectI(0, 0, Width, Height));
        if (rect.IsEmpty) return;
        foreach (var layer in Layers)
        {
            layer.OffsetX -= rect.X;
            layer.OffsetY -= rect.Y;
        }
        Width = rect.Width;
        Height = rect.Height;
        Selection = null;
    }

    public void Rotate90(bool clockwise)
    {
        var oldWidth = Width;
        ReplaceLayersWithCanvas((src, w, h) =>
        {
            var dst = new byte[src.Length];
            for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var (nx, ny) = clockwise ? (h - 1 - y, x) : (y, w - 1 - x);
                Array.Copy(src, (y * w + x) * 4, dst, (ny * h + nx) * 4, 4);
            }
            return dst;
        }, Height, oldWidth);
    }

    public void Flip(bool horizontal)
    {
        ReplaceLayersWithCanvas((src, w, h) =>
        {
            var dst = new byte[src.Length];
            for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var nx = horizontal ? w - 1 - x : x;
                var ny = horizontal ? y : h - 1 - y;
                Array.Copy(src, (y * w + x) * 4, dst, (ny * w + nx) * 4, 4);
            }
            return dst;
        }, Width, Height);
    }

    internal static byte[] ScaleBilinear(byte[] src, int srcW, int srcH, int dstW, int dstH)
    {
        var dst = new byte[dstW * dstH * 4];
        for (var y = 0; y < dstH; y++)
        {
            var fy = (y + 0.5) * srcH / dstH - 0.5;
            var y0 = Math.Clamp((int)Math.Floor(fy), 0, srcH - 1);
            var y1 = Math.Min(y0 + 1, srcH - 1);
            var ty = Math.Clamp(fy - y0, 0, 1);
            for (var x = 0; x < dstW; x++)
            {
                var fx = (x + 0.5) * srcW / dstW - 0.5;
                var x0 = Math.Clamp((int)Math.Floor(fx), 0, srcW - 1);
                var x1 = Math.Min(x0 + 1, srcW - 1);
                var tx = Math.Clamp(fx - x0, 0, 1);
                var di = (y * dstW + x) * 4;
                for (var c = 0; c < 4; c++)
                {
                    var top = src[(y0 * srcW + x0) * 4 + c] * (1 - tx) +
                              src[(y0 * srcW + x1) * 4 + c] * tx;
                    var bottom = src[(y1 * srcW + x0) * 4 + c] * (1 - tx) +
                                 src[(y1 * srcW + x1) * 4 + c] * tx;
                    dst[di + c] = (byte)Math.Round(top * (1 - ty) + bottom * ty);
                }
            }
        }
        return dst;
    }
}
