using System.Numerics;
using AITool.ImageEditor.Core;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.UI;

namespace AITool.ImageEditor;

/// <summary>
/// GPU canvas rendering with Win2D (Direct2D): layers are uploaded as GPU
/// bitmaps and composited on the GPU with blend modes and opacity, over a
/// checkerboard. Only the active layer is re-uploaded during brush strokes;
/// RefreshAll re-uploads everything. If GPU rendering fails, the app falls
/// back to the CPU WriteableBitmap path.
/// </summary>
public sealed partial class MainWindow
{
    private CanvasControl? _gpuCanvas;
    private readonly Dictionary<Layer, CanvasBitmap> _layerBitmaps = new();
    private CanvasRenderTarget? _compositeTarget;
    private CanvasImageBrush? _checkerBrush;
    private bool _gpuUploadAll = true;
    private bool _gpuFailed;

    private CanvasControl BuildGpuCanvas()
    {
        _gpuCanvas = new CanvasControl { IsHitTestVisible = false };
        _gpuCanvas.Draw += OnGpuDraw;
        _gpuCanvas.CreateResources += (_, _) =>
        {
            // Device (re)created: cached GPU resources are invalid.
            ClearGpuCache();
            _gpuCanvas.Invalidate();
        };
        return _gpuCanvas;
    }

    private void ClearGpuCache()
    {
        foreach (var bitmap in _layerBitmaps.Values)
            bitmap.Dispose();
        _layerBitmaps.Clear();
        _compositeTarget?.Dispose();
        _compositeTarget = null;
        _checkerBrush?.Dispose();
        _checkerBrush = null;
        _gpuUploadAll = true;
        _bitmap = null;
    }

    private void OnGpuDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        try
        {
            DrawGpu(sender, args.DrawingSession);
        }
        catch (Exception ex)
        {
            StartupLog.Write($"GPU draw failed, falling back to CPU: {ex.Message}");
            _gpuFailed = true;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_gpuCanvas is not null) _gpuCanvas.Visibility = Visibility.Collapsed;
                _canvasImage.Visibility = Visibility.Visible;
                RefreshCanvas();
            });
        }
    }

    private void DrawGpu(CanvasControl sender, CanvasDrawingSession session)
    {
        var device = sender.Device;
        var disposables = new List<IDisposable>();
        try
        {
            // Composite visible layers on the GPU into a document-sized target.
            if (_compositeTarget is null
                || (int)_compositeTarget.SizeInPixels.Width != _doc.Width
                || (int)_compositeTarget.SizeInPixels.Height != _doc.Height)
            {
                _compositeTarget?.Dispose();
                _compositeTarget = new CanvasRenderTarget(device, _doc.Width, _doc.Height, 96);
            }

            ICanvasImage? result = null;
            foreach (var layer in _doc.Layers)
            {
                if (!layer.Visible) continue;
                var bitmap = GetLayerBitmap(device, layer);
                var layerList = new CanvasCommandList(device);
                disposables.Add(layerList);
                using (var layerSession = layerList.CreateDrawingSession())
                {
                    layerSession.DrawImage(bitmap,
                        new Rect(layer.OffsetX, layer.OffsetY, layer.Width, layer.Height),
                        new Rect(0, 0, layer.Width, layer.Height),
                        (float)layer.Opacity,
                        CanvasImageInterpolation.NearestNeighbor);
                }

                if (result is null || layer.Blend == BlendMode.Normal)
                {
                    if (result is null)
                    {
                        result = layerList;
                    }
                    else
                    {
                        var combined = new CanvasCommandList(device);
                        disposables.Add(combined);
                        using var combinedSession = combined.CreateDrawingSession();
                        combinedSession.DrawImage(result);
                        combinedSession.DrawImage(layerList);
                        result = combined;
                    }
                }
                else
                {
                    var blend = new BlendEffect
                    {
                        Background = result,
                        Foreground = layerList,
                        Mode = layer.Blend switch
                        {
                            BlendMode.Multiply => BlendEffectMode.Multiply,
                            BlendMode.Screen => BlendEffectMode.Screen,
                            BlendMode.Overlay => BlendEffectMode.Overlay,
                            BlendMode.Darken => BlendEffectMode.Darken,
                            BlendMode.Lighten => BlendEffectMode.Lighten,
                            _ => BlendEffectMode.Multiply,
                        },
                    };
                    disposables.Add(blend);
                    result = blend;
                }
            }
            _gpuUploadAll = false;

            using (var compositeSession = _compositeTarget.CreateDrawingSession())
            {
                compositeSession.Clear(Colors.Transparent);
                if (result is not null)
                    compositeSession.DrawImage(result);
            }

            // Checkerboard + composite, scaled by zoom.
            session.Transform = Matrix3x2.CreateScale((float)_zoom);
            session.FillRectangle(new Rect(0, 0, _doc.Width, _doc.Height),
                GetCheckerBrush(device));
            session.DrawImage(_compositeTarget,
                new Rect(0, 0, _doc.Width, _doc.Height),
                new Rect(0, 0, _doc.Width, _doc.Height),
                1f,
                _zoom >= 2
                    ? CanvasImageInterpolation.NearestNeighbor
                    : CanvasImageInterpolation.Linear);
        }
        finally
        {
            foreach (var disposable in disposables)
                disposable.Dispose();
        }
    }

    private CanvasBitmap GetLayerBitmap(CanvasDevice device, Layer layer)
    {
        if (_layerBitmaps.TryGetValue(layer, out var bitmap)
            && (int)bitmap.SizeInPixels.Width == layer.Width
            && (int)bitmap.SizeInPixels.Height == layer.Height)
        {
            if (_gpuUploadAll || layer == _doc.ActiveLayer)
                bitmap.SetPixelBytes(layer.Pixels);
            return bitmap;
        }

        bitmap?.Dispose();
        bitmap = CanvasBitmap.CreateFromBytes(device, layer.Pixels,
            layer.Width, layer.Height,
            DirectXPixelFormat.B8G8R8A8UIntNormalized, 96, CanvasAlphaMode.Straight);
        _layerBitmaps[layer] = bitmap;
        return bitmap;
    }

    private CanvasImageBrush GetCheckerBrush(CanvasDevice device)
    {
        if (_checkerBrush is not null) return _checkerBrush;
        var pattern = new CanvasRenderTarget(device, 16, 16, 96);
        using (var patternSession = pattern.CreateDrawingSession())
        {
            patternSession.Clear(Color.FromArgb(255, 255, 255, 255));
            var gray = Color.FromArgb(255, 204, 204, 204);
            patternSession.FillRectangle(new Rect(0, 0, 8, 8), gray);
            patternSession.FillRectangle(new Rect(8, 8, 8, 8), gray);
        }
        _checkerBrush = new CanvasImageBrush(device, pattern)
        {
            ExtendX = CanvasEdgeBehavior.Wrap,
            ExtendY = CanvasEdgeBehavior.Wrap,
            Interpolation = CanvasImageInterpolation.NearestNeighbor,
        };
        return _checkerBrush;
    }
}
