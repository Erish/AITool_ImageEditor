using AITool.ImageEditor.Core;
using Xunit;

namespace AITool.ImageEditor.Core.Tests;

public class CoreTests
{
    private static Rgba Pixel(byte[] bgra, int width, int x, int y)
    {
        var i = (y * width + x) * 4;
        return new Rgba(bgra[i + 2], bgra[i + 1], bgra[i], bgra[i + 3]);
    }

    [Fact]
    public void Composite_BlendsLayersWithOpacityAndBlendMode()
    {
        var doc = Document.CreateBlank(4, 4, Rgba.White);
        var layer = doc.AddLayer("red");
        layer.Fill(new Rgba(255, 0, 0, 255));
        layer.Opacity = 0.5;

        var pixel = Pixel(doc.Composite(), 4, 0, 0);
        Assert.Equal(255, pixel.R);
        Assert.InRange(pixel.G, 126, 129);
        Assert.Equal(255, pixel.A);

        layer.Opacity = 1;
        layer.Blend = BlendMode.Multiply;
        pixel = Pixel(doc.Composite(), 4, 0, 0);
        Assert.Equal(new Rgba(255, 0, 0, 255), pixel);
    }

    [Fact]
    public void Composite_RespectsLayerOffsetAndVisibility()
    {
        var doc = Document.CreateBlank(10, 10, Rgba.White);
        var layer = doc.AddLayer("dot");
        layer.Width = 2;
        layer.Height = 2;
        layer.Pixels = new byte[2 * 2 * 4];
        layer.Fill(Rgba.Black);
        layer.OffsetX = 3;
        layer.OffsetY = 4;

        var composite = doc.Composite();
        Assert.Equal(Rgba.Black, Pixel(composite, 10, 3, 4));
        Assert.Equal(Rgba.White, Pixel(composite, 10, 2, 4));

        layer.Visible = false;
        Assert.Equal(Rgba.White, Pixel(doc.Composite(), 10, 3, 4));
    }

    [Fact]
    public void Brush_PaintsAndEraserRemovesAlpha()
    {
        var doc = Document.CreateBlank(20, 20, Rgba.Transparent);
        Painting.StampBrush(doc, 10, 10, radius: 4, hardness: 1, Rgba.Black, opacity: 1, erase: false);
        Assert.Equal(255, doc.ActiveLayer.GetPixel(10, 10).A);
        Assert.Equal(0, doc.ActiveLayer.GetPixel(0, 0).A);

        Painting.StampBrush(doc, 10, 10, radius: 4, hardness: 1, Rgba.Black, opacity: 1, erase: true);
        Assert.Equal(0, doc.ActiveLayer.GetPixel(10, 10).A);
    }

    [Fact]
    public void Painting_IsClippedToSelection()
    {
        var doc = Document.CreateBlank(20, 20, Rgba.Transparent);
        doc.Selection = new RectI(0, 0, 5, 20);
        Painting.StampBrush(doc, 10, 10, radius: 8, hardness: 1, Rgba.Black, opacity: 1, erase: false);
        Assert.Equal(255, doc.ActiveLayer.GetPixel(4, 10).A);
        Assert.Equal(0, doc.ActiveLayer.GetPixel(6, 10).A);
    }

    [Fact]
    public void FloodFill_StopsAtBoundaryAndHonoursTolerance()
    {
        var doc = Document.CreateBlank(10, 10, Rgba.White);
        // Vertical black wall at x=5.
        for (var y = 0; y < 10; y++) doc.ActiveLayer.SetPixel(5, y, Rgba.Black);

        Painting.FloodFill(doc, 0, 0, new Rgba(255, 0, 0, 255), opacity: 1, tolerance: 0);
        Assert.Equal(new Rgba(255, 0, 0, 255), doc.ActiveLayer.GetPixel(4, 5));
        Assert.Equal(Rgba.White, doc.ActiveLayer.GetPixel(6, 5));
        Assert.Equal(Rgba.Black, doc.ActiveLayer.GetPixel(5, 5));
    }

    [Fact]
    public void Shapes_RectangleAndEllipseFill()
    {
        var doc = Document.CreateBlank(20, 20, Rgba.Transparent);
        Painting.DrawRectangle(doc, new RectI(2, 2, 6, 4), fill: true, 1, Rgba.Black, 1);
        Assert.Equal(255, doc.ActiveLayer.GetPixel(7, 5).A);
        Assert.Equal(0, doc.ActiveLayer.GetPixel(8, 5).A);

        Painting.DrawEllipse(doc, new RectI(10, 10, 10, 10), fill: true, 1, Rgba.Black, 1);
        Assert.Equal(255, doc.ActiveLayer.GetPixel(15, 15).A);
        Assert.Equal(0, doc.ActiveLayer.GetPixel(10, 10).A);
    }

    [Fact]
    public void Filters_InvertAndGrayscale()
    {
        var doc = Document.CreateBlank(2, 2, new Rgba(10, 100, 200, 255));
        Filters.Invert(doc);
        Assert.Equal(new Rgba(245, 155, 55, 255), doc.ActiveLayer.GetPixel(0, 0));

        Filters.Grayscale(doc);
        var p = doc.ActiveLayer.GetPixel(0, 0);
        Assert.Equal(p.R, p.G);
        Assert.Equal(p.G, p.B);
    }

    [Fact]
    public void History_UndoRedoRestoresDocument()
    {
        var doc = Document.CreateBlank(8, 8, Rgba.White);
        var history = new History();
        history.Push(doc);
        Painting.FillRect(doc, new RectI(0, 0, 8, 8), Rgba.Black, 1);
        Assert.Equal(Rgba.Black, doc.ActiveLayer.GetPixel(0, 0));

        Assert.True(history.Undo(doc));
        Assert.Equal(Rgba.White, doc.ActiveLayer.GetPixel(0, 0));
        Assert.True(history.Redo(doc));
        Assert.Equal(Rgba.Black, doc.ActiveLayer.GetPixel(0, 0));
    }

    [Fact]
    public void Transforms_ResizeRotateFlipCrop()
    {
        var doc = Document.CreateBlank(4, 2, Rgba.White);
        doc.ActiveLayer.SetPixel(0, 0, Rgba.Black);

        doc.Rotate90(clockwise: true);
        Assert.Equal((2, 4), (doc.Width, doc.Height));
        // (0,0) rotates to top-right.
        Assert.Equal(Rgba.Black, doc.ActiveLayer.GetPixel(1, 0));

        doc.ResizeImage(4, 8);
        Assert.Equal((4, 8), (doc.Width, doc.Height));

        doc.Crop(new RectI(1, 1, 2, 3));
        Assert.Equal((2, 3), (doc.Width, doc.Height));

        doc.Flip(horizontal: true);
        Assert.Equal((2, 3), (doc.Width, doc.Height));
    }

    [Fact]
    public void Layers_MergeDownAndFlatten()
    {
        var doc = Document.CreateBlank(4, 4, Rgba.White);
        var layer = doc.AddLayer("top");
        layer.Fill(new Rgba(0, 0, 255, 128));

        Assert.True(doc.MergeDown());
        Assert.Single(doc.Layers);
        var p = doc.ActiveLayer.GetPixel(0, 0);
        Assert.Equal(255, p.A);
        Assert.InRange(p.R, 126, 129);
        Assert.Equal(255, p.B);

        doc.AddLayer("another");
        doc.Flatten();
        Assert.Single(doc.Layers);
    }

    [Fact]
    public void ProjectFile_RoundTripsLayers()
    {
        var doc = Document.CreateBlank(6, 5, Rgba.White);
        var layer = doc.AddLayer("描画");
        layer.Opacity = 0.75;
        layer.Blend = BlendMode.Screen;
        layer.OffsetX = 1;
        Painting.StampBrush(doc, 3, 2, radius: 2, hardness: 0.5,
            new Rgba(12, 34, 56, 255), opacity: 1, erase: false);

        using var stream = new MemoryStream();
        ProjectFile.Save(doc, stream);
        stream.Position = 0;
        var loaded = ProjectFile.Load(stream);

        Assert.Equal((6, 5), (loaded.Width, loaded.Height));
        Assert.Equal(2, loaded.Layers.Count);
        Assert.Equal("描画", loaded.Layers[1].Name);
        Assert.Equal(0.75, loaded.Layers[1].Opacity);
        Assert.Equal(BlendMode.Screen, loaded.Layers[1].Blend);
        Assert.Equal(doc.Layers[1].Pixels, loaded.Layers[1].Pixels);
    }

    [Fact]
    public void MoveLayer_ReordersAndKeepsActiveLayer()
    {
        var doc = Document.CreateBlank(4, 4, Rgba.White);
        doc.Layers[0].Name = "A";
        doc.AddLayer("B");
        doc.AddLayer("C");
        doc.ActiveIndex = 0; // A active

        Assert.True(doc.MoveLayer(0, 2));
        Assert.Equal(new[] { "B", "C", "A" }, doc.Layers.Select(l => l.Name));
        Assert.Equal("A", doc.ActiveLayer.Name);

        Assert.True(doc.MoveLayer(2, 0));
        Assert.Equal(new[] { "A", "B", "C" }, doc.Layers.Select(l => l.Name));
        Assert.Equal("A", doc.ActiveLayer.Name);

        Assert.False(doc.MoveLayer(1, 1));
        Assert.False(doc.MoveLayer(9, 0));
    }

    [Fact]
    public void PsdFile_RoundTripsLayers()
    {
        var doc = Document.CreateBlank(16, 12, new Rgba(200, 30, 30, 255));
        doc.Layers[0].Name = "背景レイヤー";
        var top = doc.AddLayer("描画レイヤー");
        top.Opacity = 0.5;
        top.Blend = BlendMode.Multiply;
        top.Visible = false;
        top.OffsetX = 3;
        top.OffsetY = 2;
        top.Width = 8;
        top.Height = 6;
        top.Pixels = new byte[8 * 6 * 4];
        top.Fill(new Rgba(10, 20, 200, 128));
        top.SetPixel(0, 0, new Rgba(1, 2, 3, 4));

        using var stream = new MemoryStream();
        PsdFile.Save(doc, stream);
        Assert.True(stream.Length > 100);
        stream.Position = 0;
        var loaded = PsdFile.Load(stream);

        Assert.Equal((16, 12), (loaded.Width, loaded.Height));
        Assert.Equal(2, loaded.Layers.Count);
        Assert.Equal("背景レイヤー", loaded.Layers[0].Name);
        Assert.Equal(new Rgba(200, 30, 30, 255), loaded.Layers[0].GetPixel(0, 0));

        var loadedTop = loaded.Layers[1];
        Assert.Equal("描画レイヤー", loadedTop.Name);
        Assert.Equal(0.5, loadedTop.Opacity, precision: 2);
        Assert.Equal(BlendMode.Multiply, loadedTop.Blend);
        Assert.False(loadedTop.Visible);
        Assert.Equal((3, 2), (loadedTop.OffsetX, loadedTop.OffsetY));
        Assert.Equal((8, 6), (loadedTop.Width, loadedTop.Height));
        Assert.Equal(top.Pixels, loadedTop.Pixels);
    }

    [Fact]
    public void StampMask_PaintsColorThroughAlpha()
    {
        var doc = Document.CreateBlank(4, 4, Rgba.Transparent);
        var mask = new byte[] { 255, 0, 0, 128 };
        Painting.StampMask(doc, 1, 1, 2, 2, mask, new Rgba(255, 0, 0, 255), opacity: 1);
        Assert.Equal(new Rgba(255, 0, 0, 255), doc.ActiveLayer.GetPixel(1, 1));
        Assert.Equal(0, doc.ActiveLayer.GetPixel(2, 1).A);
        Assert.InRange(doc.ActiveLayer.GetPixel(2, 2).A, 127, 129);
    }
}
