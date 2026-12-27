namespace AITool.ImageEditor.Core;

/// <summary>
/// Painting operations on the active layer. Coordinates are document
/// coordinates; painting is clipped to the layer and to the selection
/// rectangle when one is set.
/// </summary>
public static class Painting
{
    private static bool InSelection(Document doc, int x, int y) =>
        doc.Selection is not { } sel || sel.Contains(x, y);

    /// <summary>
    /// Stamps one round brush dab centered at (cx, cy).
    /// <paramref name="hardness"/> 0..1 controls the soft edge; with
    /// <paramref name="erase"/> the dab removes alpha instead of painting.
    /// </summary>
    public static void StampBrush(Document doc, double cx, double cy, double radius,
        double hardness, Rgba color, double opacity, bool erase)
    {
        var layer = doc.ActiveLayer;
        radius = Math.Max(0.5, radius);
        var x0 = (int)Math.Floor(cx - radius);
        var x1 = (int)Math.Ceiling(cx + radius);
        var y0 = (int)Math.Floor(cy - radius);
        var y1 = (int)Math.Ceiling(cy + radius);

        for (var y = y0; y <= y1; y++)
        for (var x = x0; x <= x1; x++)
        {
            var lx = x - layer.OffsetX;
            var ly = y - layer.OffsetY;
            if (lx < 0 || ly < 0 || lx >= layer.Width || ly >= layer.Height) continue;
            if (!InSelection(doc, x, y)) continue;

            var dist = Math.Sqrt((x + 0.5 - cx) * (x + 0.5 - cx) +
                                 (y + 0.5 - cy) * (y + 0.5 - cy)) / radius;
            if (dist > 1) continue;
            double falloff;
            if (dist <= hardness) falloff = 1;
            else
            {
                var t = (dist - hardness) / Math.Max(0.001, 1 - hardness);
                falloff = 1 - t * t * (3 - 2 * t); // smoothstep
            }

            var i = (ly * layer.Width + lx) * 4;
            if (erase)
            {
                var a = layer.Pixels[i + 3] * (1 - falloff * opacity);
                layer.Pixels[i + 3] = (byte)Math.Clamp(Math.Round(a), 0, 255);
            }
            else
            {
                var sa = color.A / 255.0 * opacity * falloff;
                if (sa <= 0) continue;
                Document.BlendPixel(layer.Pixels, i,
                    color.R / 255.0, color.G / 255.0, color.B / 255.0, sa, BlendMode.Normal);
            }
        }
    }

    /// <summary>Paints a stroke segment with evenly spaced dabs.</summary>
    public static void StrokeSegment(Document doc, double x1, double y1, double x2, double y2,
        double radius, double hardness, Rgba color, double opacity, bool erase)
    {
        var length = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
        var spacing = Math.Max(1.0, radius * 0.25);
        var steps = Math.Max(1, (int)Math.Ceiling(length / spacing));
        for (var s = 0; s <= steps; s++)
        {
            var t = (double)s / steps;
            StampBrush(doc, x1 + (x2 - x1) * t, y1 + (y2 - y1) * t,
                radius, hardness, color, opacity, erase);
        }
    }

    /// <summary>Flood fill from a document position with a per-channel tolerance.</summary>
    public static void FloodFill(Document doc, int startX, int startY,
        Rgba color, double opacity, int tolerance)
    {
        var layer = doc.ActiveLayer;
        var sx = startX - layer.OffsetX;
        var sy = startY - layer.OffsetY;
        if (sx < 0 || sy < 0 || sx >= layer.Width || sy >= layer.Height) return;
        if (!InSelection(doc, startX, startY)) return;

        var seed = layer.GetPixel(sx, sy);
        bool Matches(int x, int y)
        {
            var p = layer.GetPixel(x, y);
            return Math.Abs(p.R - seed.R) <= tolerance &&
                   Math.Abs(p.G - seed.G) <= tolerance &&
                   Math.Abs(p.B - seed.B) <= tolerance &&
                   Math.Abs(p.A - seed.A) <= tolerance;
        }

        var visited = new bool[layer.Width * layer.Height];
        var stack = new Stack<(int X, int Y)>();
        stack.Push((sx, sy));
        var sa = color.A / 255.0 * opacity;

        while (stack.Count > 0)
        {
            var (x, y) = stack.Pop();
            // Scan left/right along this row (scanline flood fill).
            var left = x;
            while (left >= 0 && !visited[y * layer.Width + left] && Matches(left, y) &&
                   InSelection(doc, left + layer.OffsetX, y + layer.OffsetY))
                left--;
            left++;

            var spanAbove = false;
            var spanBelow = false;
            for (var cx = left; cx < layer.Width; cx++)
            {
                var index = y * layer.Width + cx;
                if (visited[index] || !Matches(cx, y) ||
                    !InSelection(doc, cx + layer.OffsetX, y + layer.OffsetY))
                    break;
                visited[index] = true;
                Document.BlendPixel(layer.Pixels, index * 4,
                    color.R / 255.0, color.G / 255.0, color.B / 255.0, sa, BlendMode.Normal);

                if (y > 0)
                {
                    var above = !visited[(y - 1) * layer.Width + cx] && Matches(cx, y - 1) &&
                                InSelection(doc, cx + layer.OffsetX, y - 1 + layer.OffsetY);
                    if (above && !spanAbove) stack.Push((cx, y - 1));
                    spanAbove = above;
                }
                if (y < layer.Height - 1)
                {
                    var below = !visited[(y + 1) * layer.Width + cx] && Matches(cx, y + 1) &&
                                InSelection(doc, cx + layer.OffsetX, y + 1 + layer.OffsetY);
                    if (below && !spanBelow) stack.Push((cx, y + 1));
                    spanBelow = below;
                }
            }
        }
    }

    public static void DrawRectangle(Document doc, RectI rect, bool fill,
        double thickness, Rgba color, double opacity)
    {
        if (fill)
        {
            FillRect(doc, rect, color, opacity);
            return;
        }
        var r = Math.Max(0.5, thickness / 2);
        StrokeSegment(doc, rect.X, rect.Y, rect.Right, rect.Y, r, 1, color, opacity, false);
        StrokeSegment(doc, rect.Right, rect.Y, rect.Right, rect.Bottom, r, 1, color, opacity, false);
        StrokeSegment(doc, rect.Right, rect.Bottom, rect.X, rect.Bottom, r, 1, color, opacity, false);
        StrokeSegment(doc, rect.X, rect.Bottom, rect.X, rect.Y, r, 1, color, opacity, false);
    }

    public static void DrawEllipse(Document doc, RectI rect, bool fill,
        double thickness, Rgba color, double opacity)
    {
        var layer = doc.ActiveLayer;
        var cx = rect.X + rect.Width / 2.0;
        var cy = rect.Y + rect.Height / 2.0;
        var rx = Math.Max(0.5, rect.Width / 2.0);
        var ry = Math.Max(0.5, rect.Height / 2.0);
        var innerRx = Math.Max(0, rx - thickness);
        var innerRy = Math.Max(0, ry - thickness);
        var sa = color.A / 255.0 * opacity;

        for (var y = rect.Y; y < rect.Bottom; y++)
        for (var x = rect.X; x < rect.Right; x++)
        {
            var lx = x - layer.OffsetX;
            var ly = y - layer.OffsetY;
            if (lx < 0 || ly < 0 || lx >= layer.Width || ly >= layer.Height) continue;
            if (!InSelection(doc, x, y)) continue;
            var nx = (x + 0.5 - cx) / rx;
            var ny = (y + 0.5 - cy) / ry;
            if (nx * nx + ny * ny > 1) continue;
            if (!fill && innerRx > 0 && innerRy > 0)
            {
                var ix = (x + 0.5 - cx) / innerRx;
                var iy = (y + 0.5 - cy) / innerRy;
                if (ix * ix + iy * iy <= 1) continue;
            }
            Document.BlendPixel(layer.Pixels, (ly * layer.Width + lx) * 4,
                color.R / 255.0, color.G / 255.0, color.B / 255.0, sa, BlendMode.Normal);
        }
    }

    /// <summary>Fills a document rectangle (clipped to layer and selection).</summary>
    public static void FillRect(Document doc, RectI rect, Rgba color, double opacity)
    {
        var layer = doc.ActiveLayer;
        var sa = color.A / 255.0 * opacity;
        for (var y = rect.Y; y < rect.Bottom; y++)
        for (var x = rect.X; x < rect.Right; x++)
        {
            var lx = x - layer.OffsetX;
            var ly = y - layer.OffsetY;
            if (lx < 0 || ly < 0 || lx >= layer.Width || ly >= layer.Height) continue;
            if (!InSelection(doc, x, y)) continue;
            Document.BlendPixel(layer.Pixels, (ly * layer.Width + lx) * 4,
                color.R / 255.0, color.G / 255.0, color.B / 255.0, sa, BlendMode.Normal);
        }
    }

    /// <summary>Clears the selection (or the whole active layer without one).</summary>
    public static void Clear(Document doc)
    {
        var layer = doc.ActiveLayer;
        var rect = doc.Selection ?? new RectI(layer.OffsetX, layer.OffsetY, layer.Width, layer.Height);
        for (var y = rect.Y; y < rect.Bottom; y++)
        for (var x = rect.X; x < rect.Right; x++)
        {
            var lx = x - layer.OffsetX;
            var ly = y - layer.OffsetY;
            if (lx < 0 || ly < 0 || lx >= layer.Width || ly >= layer.Height) continue;
            var i = (ly * layer.Width + lx) * 4;
            layer.Pixels[i] = layer.Pixels[i + 1] = layer.Pixels[i + 2] = layer.Pixels[i + 3] = 0;
        }
    }

    /// <summary>
    /// Stamps an alpha mask (e.g. rendered text) in the given color with its
    /// top-left corner at a document position.
    /// </summary>
    public static void StampMask(Document doc, int originX, int originY,
        int width, int height, byte[] alphaMask, Rgba color, double opacity)
    {
        var layer = doc.ActiveLayer;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var docX = originX + x;
            var docY = originY + y;
            var lx = docX - layer.OffsetX;
            var ly = docY - layer.OffsetY;
            if (lx < 0 || ly < 0 || lx >= layer.Width || ly >= layer.Height) continue;
            if (!InSelection(doc, docX, docY)) continue;
            var sa = alphaMask[y * width + x] / 255.0 * color.A / 255.0 * opacity;
            if (sa <= 0) continue;
            Document.BlendPixel(layer.Pixels, (ly * layer.Width + lx) * 4,
                color.R / 255.0, color.G / 255.0, color.B / 255.0, sa, BlendMode.Normal);
        }
    }
}
