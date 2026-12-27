using AITool.ImageEditor.Core;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace AITool.ImageEditor;

public sealed partial class MainWindow
{
    private bool _stroking;
    private bool _dragging;
    private bool _historyPushedForDrag;
    private Point _lastDocPoint;
    private Point _dragStartDoc;
    private Point _panStartPointer;
    private double _panStartX;
    private double _panStartY;
    private int _moveStartOffsetX;
    private int _moveStartOffsetY;
    private Rgba _strokeColor;
    private bool _zoomDragging;
    private Point _zoomDragStart;
    private Point _zoomDragDocPoint;
    private double _zoomDragStartZoom;

    private Point ToDocPoint(PointerRoutedEventArgs e)
    {
        var pos = e.GetCurrentPoint(_canvasHost).Position;
        return new Point(pos.X / _zoom, pos.Y / _zoom);
    }

    private void OnCanvasPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _root.Focus(FocusState.Programmatic);
        var point = e.GetCurrentPoint(_canvasHost);
        var docPoint = ToDocPoint(e);
        var right = point.Properties.IsRightButtonPressed;
        var middle = point.Properties.IsMiddleButtonPressed;
        _canvasHost.CapturePointer(e.Pointer);
        _dragging = true;
        _historyPushedForDrag = false;
        _dragStartDoc = docPoint;
        _lastDocPoint = docPoint;

        // Ctrl+Space+drag: scrubby zoom anchored at the pressed point.
        if (IsKeyDown(VirtualKey.Control) && IsKeyDown(VirtualKey.Space))
        {
            _zoomDragging = true;
            _zoomDragStart = e.GetCurrentPoint(_scroller).Position;
            _zoomDragDocPoint = docPoint;
            _zoomDragStartZoom = _zoom;
            e.Handled = true;
            return;
        }

        if (_tool == Tool.Hand || middle)
        {
            _panStartPointer = e.GetCurrentPoint(_scroller).Position;
            _panStartX = _scroller.HorizontalOffset;
            _panStartY = _scroller.VerticalOffset;
            return;
        }

        switch (_tool)
        {
            case Tool.Brush:
            case Tool.Pencil:
            case Tool.Eraser:
                _history.Push(_doc);
                _historyPushedForDrag = true;
                _stroking = true;
                _strokeColor = right ? BgRgba : FgRgba;
                StampAt(docPoint);
                MarkDirty();
                RefreshCanvas();
                break;

            case Tool.Fill:
                Execute(() => Painting.FloodFill(_doc, (int)docPoint.X, (int)docPoint.Y,
                    right ? BgRgba : FgRgba, _brushOpacity, _tolerance), refreshLayers: false);
                break;

            case Tool.Eyedropper:
            {
                var picked = _doc.GetCompositePixel((int)docPoint.X, (int)docPoint.Y);
                var color = Windows.UI.Color.FromArgb(255, picked.R, picked.G, picked.B);
                if (right) _bg = color;
                else _fg = color;
                UpdateColorSwatches();
                break;
            }

            case Tool.Move:
                _moveStartOffsetX = _doc.ActiveLayer.OffsetX;
                _moveStartOffsetY = _doc.ActiveLayer.OffsetY;
                break;

            case Tool.Line:
            case Tool.Rectangle:
            case Tool.Ellipse:
                _strokeColor = right ? BgRgba : FgRgba;
                StartPreview(docPoint);
                break;

            case Tool.Text:
                _ = AddTextAsync((int)docPoint.X, (int)docPoint.Y);
                break;

            case Tool.Select:
                break;
        }
        e.Handled = true;
    }

    private void StampAt(Point docPoint)
    {
        var hardness = _tool == Tool.Pencil ? 1.0 : _hardness;
        Painting.StampBrush(_doc, docPoint.X, docPoint.Y, _brushSize / 2, hardness,
            _strokeColor, _brushOpacity, erase: _tool == Tool.Eraser);
    }

    private void OnCanvasPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var docPoint = ToDocPoint(e);
        UpdateStatus(docPoint);
        UpdateBrushCursor(docPoint);

        if (!_dragging) return;

        if (_zoomDragging)
        {
            var pos = e.GetCurrentPoint(_scroller).Position;
            var delta = (pos.X - _zoomDragStart.X) + (_zoomDragStart.Y - pos.Y);
            SetZoomAnchored(_zoomDragStartZoom * Math.Pow(2, delta / 200),
                _zoomDragDocPoint, _zoomDragStart);
            return;
        }

        if (_tool == Tool.Hand || e.GetCurrentPoint(_canvasHost).Properties.IsMiddleButtonPressed)
        {
            var pos = e.GetCurrentPoint(_scroller).Position;
            _scroller.ChangeView(
                _panStartX - (pos.X - _panStartPointer.X),
                _panStartY - (pos.Y - _panStartPointer.Y),
                null, disableAnimation: true);
            return;
        }

        switch (_tool)
        {
            case Tool.Brush:
            case Tool.Pencil:
            case Tool.Eraser:
                if (!_stroking) return;
                Painting.StrokeSegment(_doc, _lastDocPoint.X, _lastDocPoint.Y,
                    docPoint.X, docPoint.Y, _brushSize / 2,
                    _tool == Tool.Pencil ? 1.0 : _hardness,
                    _strokeColor, _brushOpacity, erase: _tool == Tool.Eraser);
                RefreshCanvas();
                break;

            case Tool.Move:
            {
                var dx = (int)Math.Round(docPoint.X - _dragStartDoc.X);
                var dy = (int)Math.Round(docPoint.Y - _dragStartDoc.Y);
                if ((dx != 0 || dy != 0) && !_historyPushedForDrag)
                {
                    _history.Push(_doc);
                    _historyPushedForDrag = true;
                    MarkDirty();
                }
                _doc.ActiveLayer.OffsetX = _moveStartOffsetX + dx;
                _doc.ActiveLayer.OffsetY = _moveStartOffsetY + dy;
                RefreshCanvas();
                break;
            }

            case Tool.Select:
            {
                var rect = RectI.FromCorners((int)_dragStartDoc.X, (int)_dragStartDoc.Y,
                    (int)docPoint.X, (int)docPoint.Y);
                _selectionRect.Visibility = Visibility.Visible;
                _selectionRect.Width = rect.Width * _zoom;
                _selectionRect.Height = rect.Height * _zoom;
                Canvas.SetLeft(_selectionRect, rect.X * _zoom);
                Canvas.SetTop(_selectionRect, rect.Y * _zoom);
                break;
            }

            case Tool.Line:
            case Tool.Rectangle:
            case Tool.Ellipse:
                UpdatePreview(docPoint);
                break;
        }
        _lastDocPoint = docPoint;
    }

    private void OnCanvasPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var docPoint = ToDocPoint(e);
        _canvasHost.ReleasePointerCapture(e.Pointer);
        var wasDragging = _dragging;
        _dragging = false;
        _stroking = false;
        if (_zoomDragging)
        {
            _zoomDragging = false;
            e.Handled = true;
            return;
        }
        if (!wasDragging) return;

        switch (_tool)
        {
            case Tool.Select:
            {
                var rect = RectI.FromCorners((int)_dragStartDoc.X, (int)_dragStartDoc.Y,
                    (int)docPoint.X, (int)docPoint.Y)
                    .Intersect(new RectI(0, 0, _doc.Width, _doc.Height));
                _doc.Selection = rect.IsEmpty ? null : rect;
                RefreshCanvas();
                UpdateStatus(docPoint);
                break;
            }

            case Tool.Line:
            case Tool.Rectangle:
            case Tool.Ellipse:
            {
                ClearPreview();
                var rect = RectI.FromCorners((int)_dragStartDoc.X, (int)_dragStartDoc.Y,
                    (int)docPoint.X, (int)docPoint.Y);
                _history.Push(_doc);
                MarkDirty();
                switch (_tool)
                {
                    case Tool.Line:
                        Painting.StrokeSegment(_doc, _dragStartDoc.X, _dragStartDoc.Y,
                            docPoint.X, docPoint.Y, Math.Max(0.5, _brushSize / 2), 1,
                            _strokeColor, _brushOpacity, erase: false);
                        break;
                    case Tool.Rectangle:
                        Painting.DrawRectangle(_doc, rect, _shapeFill, _brushSize,
                            _strokeColor, _brushOpacity);
                        break;
                    case Tool.Ellipse:
                        Painting.DrawEllipse(_doc, rect, _shapeFill, _brushSize,
                            _strokeColor, _brushOpacity);
                        break;
                }
                RefreshCanvas();
                break;
            }
        }
        e.Handled = true;
    }

    private void OnCanvasWheel(object sender, PointerRoutedEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control)) return;
        var delta = e.GetCurrentPoint(_canvasHost).Properties.MouseWheelDelta;
        SetZoom(_zoom * (delta > 0 ? 1.1 : 1 / 1.1));
        e.Handled = true;
    }

    private void UpdateBrushCursor(Point docPoint)
    {
        var show = _tool is Tool.Brush or Tool.Pencil or Tool.Eraser;
        _brushCursor.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var diameter = _brushSize * _zoom;
        _brushCursor.Width = diameter;
        _brushCursor.Height = diameter;
        Canvas.SetLeft(_brushCursor, docPoint.X * _zoom - diameter / 2);
        Canvas.SetTop(_brushCursor, docPoint.Y * _zoom - diameter / 2);
    }

    private void StartPreview(Point docPoint)
    {
        ClearPreview();
        var brush = new SolidColorBrush(Windows.UI.Color.FromArgb(
            _strokeColor.A, _strokeColor.R, _strokeColor.G, _strokeColor.B));
        _previewShape = _tool switch
        {
            Tool.Line => new Line
            {
                X1 = docPoint.X * _zoom,
                Y1 = docPoint.Y * _zoom,
                X2 = docPoint.X * _zoom,
                Y2 = docPoint.Y * _zoom,
                Stroke = brush,
                StrokeThickness = Math.Max(1, _brushSize * _zoom),
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            },
            Tool.Rectangle => new Rectangle
            {
                Stroke = brush,
                StrokeThickness = Math.Max(1, _brushSize * _zoom),
                Fill = _shapeFill ? brush : null,
            },
            _ => new Ellipse
            {
                Stroke = brush,
                StrokeThickness = Math.Max(1, _brushSize * _zoom),
                Fill = _shapeFill ? brush : null,
            },
        };
        _previewShape.IsHitTestVisible = false;
        _overlay.Children.Add(_previewShape);
    }

    private void UpdatePreview(Point docPoint)
    {
        if (_previewShape is null) return;
        if (_previewShape is Line line)
        {
            line.X2 = docPoint.X * _zoom;
            line.Y2 = docPoint.Y * _zoom;
            return;
        }
        var rect = RectI.FromCorners((int)_dragStartDoc.X, (int)_dragStartDoc.Y,
            (int)docPoint.X, (int)docPoint.Y);
        _previewShape.Width = rect.Width * _zoom;
        _previewShape.Height = rect.Height * _zoom;
        Canvas.SetLeft(_previewShape, rect.X * _zoom);
        Canvas.SetTop(_previewShape, rect.Y * _zoom);
    }

    private void ClearPreview()
    {
        if (_previewShape is not null)
        {
            _overlay.Children.Remove(_previewShape);
            _previewShape = null;
        }
    }

    private static bool IsKeyDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key)
            .HasFlag(CoreVirtualKeyStates.Down);

    // ---------- zoom ----------

    /// <summary>Zooms while keeping the given document point at the anchor screen position.</summary>
    private void SetZoomAnchored(double zoom, Point docPoint, Point anchor)
    {
        _zoom = Math.Clamp(zoom, 0.05, 16);
        RefreshCanvas();
        var hostLeft = (_canvasFrame.Width - _canvasHost.Width) / 2;
        var hostTop = (_canvasFrame.Height - _canvasHost.Height) / 2;
        _scroller.ChangeView(
            hostLeft + docPoint.X * _zoom - anchor.X,
            hostTop + docPoint.Y * _zoom - anchor.Y,
            null, disableAnimation: true);
        UpdateStatus(null);
    }

    private void SetZoom(double zoom)
    {
        var oldZoom = _zoom;
        _zoom = Math.Clamp(zoom, 0.05, 16);
        RefreshCanvas();
        if (Math.Abs(oldZoom - _zoom) > 0.0001 && _scroller.ScrollableWidth > 0)
        {
            var ratio = _zoom / oldZoom;
            _scroller.ChangeView(
                _scroller.HorizontalOffset * ratio,
                _scroller.VerticalOffset * ratio,
                null, disableAnimation: true);
        }
        UpdateStatus(null);
    }

    private void FitZoom()
    {
        var viewportWidth = _scroller.ViewportWidth;
        var viewportHeight = _scroller.ViewportHeight;
        if (viewportWidth <= 0 || viewportHeight <= 0)
        {
            SetZoom(1);
            return;
        }
        var zoom = Math.Min((viewportWidth - 64) / _doc.Width,
                            (viewportHeight - 64) / _doc.Height);
        SetZoom(Math.Min(zoom, 1));
        _scroller.ChangeView(0, 0, null, disableAnimation: true);
    }
}
