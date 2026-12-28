using System.Runtime.InteropServices.WindowsRuntime;
using AITool.ImageEditor.Core;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace AITool.ImageEditor;

public sealed partial class MainWindow : Window
{
    private enum Tool
    {
        Move, Select, Brush, Pencil, Eraser, Fill, Eyedropper,
        Line, Rectangle, Ellipse, Text, Hand,
    }

    /// <summary>Per-tab document state; each tab keeps its own history and zoom.</summary>
    private sealed class EditorTab
    {
        public EditorTab(Document doc, string? filePath)
        {
            Doc = doc;
            FilePath = filePath;
        }

        public Document Doc;
        public readonly History History = new();
        public string? FilePath;
        public bool Dirty;
        public double Zoom = 1.0;
        /// <summary>True for the untouched initial blank tab, reused by the first open/new.</summary>
        public bool IsInitialBlank;
        public string DisplayName =>
            (FilePath is null ? "無題" : System.IO.Path.GetFileName(FilePath)) + (Dirty ? " *" : "");
    }

    private readonly List<EditorTab> _tabs = new();
    private EditorTab _activeTab;

    // Active-tab state, accessed through these so the rest of the code is tab-agnostic.
    private Document _doc
    {
        get => _activeTab.Doc;
        set => _activeTab.Doc = value;
    }
    private History _history => _activeTab.History;
    private string? _filePath
    {
        get => _activeTab.FilePath;
        set => _activeTab.FilePath = value;
    }
    private bool _dirty
    {
        get => _activeTab.Dirty;
        set => _activeTab.Dirty = value;
    }
    private double _zoom
    {
        get => _activeTab.Zoom;
        set => _activeTab.Zoom = value;
    }

    private Tool _tool = Tool.Brush;
    private Color _fg = Colors.Black;
    private Color _bg = Colors.White;
    private double _brushSize = 24;
    private double _brushOpacity = 1.0;
    private double _hardness = 0.8;
    private int _tolerance = 32;
    private bool _shapeFill;

    private Grid _root = null!;
    private ScrollViewer _scroller = null!;
    private Grid _canvasFrame = null!;
    private Canvas _canvasHost = null!;
    private Image _canvasImage = null!;
    private Canvas _overlay = null!;
    private Canvas _hiddenHost = null!;
    private WriteableBitmap? _bitmap;
    private readonly Rectangle _selectionRect = new()
    {
        Stroke = new SolidColorBrush(Colors.DeepSkyBlue),
        StrokeThickness = 1,
        StrokeDashArray = new DoubleCollection { 4, 4 },
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };
    private readonly Ellipse _brushCursor = new()
    {
        Stroke = new SolidColorBrush(Colors.Gray),
        StrokeThickness = 1,
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };
    private Shape? _previewShape;

    private readonly Dictionary<Tool, Button> _toolButtons = new();
    private readonly Dictionary<Tool, List<Shape>> _toolIconShapes = new();
    private StackPanel _tabStrip = null!;
    private readonly List<Border> _cardBorders = new();
    private TextBlock _toolNameText = null!;
    private TextBlock _statusText = null!;
    private TextBlock _zoomText = null!;
    private StackPanel _layersPanel = null!;
    private readonly List<Border> _layerRows = new();
    private Border? _dragRow;
    private Border? _dropIndicatorRow;
    private int _dragLayerIndex;
    private int _dragDisplayIndex;
    private double _dragStartY;
    private double _dragRowHeight = 46;
    private bool _layerDragging;
    private DateTime _lastLayerDragEnd = DateTime.MinValue;
    private Slider _layerOpacitySlider = null!;
    private ComboBox _blendBox = null!;
    private Border _fgSwatch = null!;
    private Border _bgSwatch = null!;
    private TextBox _hexBox = null!;
    private bool _refreshingLayers;

    private Rgba FgRgba => new(_fg.R, _fg.G, _fg.B, _fg.A);
    private Rgba BgRgba => new(_bg.R, _bg.G, _bg.B, _bg.A);

    public MainWindow()
    {
        _activeTab = new EditorTab(Document.CreateBlank(1280, 720, Rgba.White), null)
        {
            IsInitialBlank = true,
        };
        _tabs.Add(_activeTab);
        Title = "AITool ImageEditor";
        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption =
            Microsoft.UI.Windowing.TitleBarHeightOption.Tall;
        AppWindow.Resize(new SizeInt32(1440, 900));
        BuildLayout();
        RefreshAll();
        SelectTool(Tool.Brush);
        UpdateColorSwatches();
        // Fit the initial document once the scroller has a size.
        DispatcherQueue.TryEnqueue(() => { FitZoom(); _root.Focus(FocusState.Programmatic); });
    }

    // ---------- layout ----------

    private void BuildLayout()
    {
        _root = new Grid
        {
            // No RequestedTheme: follows the Windows light/dark setting live.
            Background = new SolidColorBrush(Colors.Transparent),
        };
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.KeyDown += OnKeyDown;
        _root.KeyUp += OnKeyUp;
        _root.IsTabStop = true;
        _root.ActualThemeChanged += (_, _) => RefreshTheme();

        var titleBar = BuildTitleBar();
        Grid.SetRow(titleBar, 0);
        _root.Children.Add(titleBar);
        SetTitleBar(titleBar);

        var optionsBar = BuildOptionsBar();
        Grid.SetRow(optionsBar, 1);
        _root.Children.Add(optionsBar);

        var tabBar = BuildTabBar();
        Grid.SetRow(tabBar, 2);
        _root.Children.Add(tabBar);

        var main = new Grid();
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        Grid.SetRow(main, 3);
        _root.Children.Add(main);

        var toolbar = BuildToolbar();
        Grid.SetColumn(toolbar, 0);
        main.Children.Add(toolbar);

        _canvasImage = new Image
        {
            Stretch = Stretch.Fill,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        _overlay = new Canvas { IsHitTestVisible = false };
        _overlay.Children.Add(_selectionRect);
        _overlay.Children.Add(_brushCursor);
        _canvasHost = new Canvas
        {
            Background = new SolidColorBrush(Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _canvasHost.Children.Add(BuildGpuCanvas());
        _canvasHost.Children.Add(_canvasImage);
        _canvasHost.Children.Add(_overlay);
        _canvasHost.PointerPressed += OnCanvasPointerPressed;
        _canvasHost.PointerMoved += OnCanvasPointerMoved;
        _canvasHost.PointerReleased += OnCanvasPointerReleased;
        _canvasHost.PointerExited += (_, _) => _brushCursor.Visibility = Visibility.Collapsed;
        _canvasHost.PointerWheelChanged += OnCanvasWheel;

        _canvasFrame = new Grid();
        _canvasFrame.Children.Add(_canvasHost);
        _scroller = new ScrollViewer
        {
            Content = _canvasFrame,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Theme.CanvasSurround(_root),
        };
        _scroller.SizeChanged += (_, _) => UpdateCanvasFrame();
        Grid.SetColumn(_scroller, 1);
        main.Children.Add(_scroller);

        var rightPanel = BuildRightPanel();
        Grid.SetColumn(rightPanel, 2);
        main.Children.Add(rightPanel);

        _statusText = new TextBlock
        {
            Margin = new Thickness(12, 4, 12, 6),
            FontSize = 12,
            FontFamily = new FontFamily("Consolas"),
            Foreground = Theme.SecondaryText(_root),
        };
        Grid.SetRow(_statusText, 4);
        _root.Children.Add(_statusText);

        // Off-screen host used to render text-tool glyphs to pixels.
        _hiddenHost = new Canvas
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(-10000, 0, 0, 0),
            IsHitTestVisible = false,
        };
        Grid.SetRowSpan(_hiddenHost, 5);
        _root.Children.Add(_hiddenHost);

        Content = _root;
    }

    private Grid BuildTitleBar()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version;
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Padding = new Thickness(16, 8, 140, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(new FontIcon
        {
            Glyph = "\uE790",
            FontSize = 18,
            VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "AITool ImageEditor",
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = version is null ? "" : $"v{version.Major}.{version.Minor}.{version.Build}",
            FontSize = 12,
            Foreground = Theme.SecondaryText(_root),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var menuBar = BuildMenuBar();
        menuBar.VerticalAlignment = VerticalAlignment.Center;
        menuBar.Margin = new Thickness(12, 0, 0, 0);
        panel.Children.Add(menuBar);
        return new Grid { Children = { panel } };
    }

    /// <summary>Card surface (Fluent fill + stroke, 8px corners) that recolors on theme change.</summary>
    private Border Card(UIElement child, Thickness margin)
    {
        var border = new Border
        {
            Child = child,
            Margin = margin,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = Theme.Card(_root),
            BorderBrush = Theme.Stroke(_root),
        };
        _cardBorders.Add(border);
        return border;
    }

    private void RefreshTheme()
    {
        foreach (var border in _cardBorders)
        {
            border.Background = Theme.Card(_root);
            border.BorderBrush = Theme.Stroke(_root);
        }
        if (_scroller is not null) _scroller.Background = Theme.CanvasSurround(_root);
        if (_statusText is not null) _statusText.Foreground = Theme.SecondaryText(_root);
        RefreshTabStrip();
        if (_layersPanel is not null) RefreshLayers();
        HighlightToolButtons();
    }

    // ---------- document tabs ----------

    private Border BuildTabBar()
    {
        _tabStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Padding = new Thickness(4, 4, 4, 0),
        };
        RefreshTabStrip();
        return new Border
        {
            Child = new ScrollViewer
            {
                Content = _tabStrip,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
            Background = new SolidColorBrush(Colors.Transparent),
        };
    }

    private void RefreshTabStrip()
    {
        if (_tabStrip is null) return;
        _tabStrip.Children.Clear();
        foreach (var tab in _tabs)
        {
            var captured = tab;
            var isActive = tab == _activeTab;

            var name = new TextBlock
            {
                Text = tab.DisplayName,
                FontSize = 12,
                MaxWidth = 180,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var close = new Button
            {
                Content = "×",
                FontSize = 12,
                Padding = new Thickness(4, 0, 4, 2),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(close, "タブを閉じる (Ctrl+W)");
            AutomationProperties.SetName(close, $"{tab.DisplayName} を閉じる");
            close.Click += (_, _) => _ = CloseTabAsync(captured);

            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Padding = new Thickness(10, 5, 4, 5),
            };
            content.Children.Add(name);
            content.Children.Add(close);

            var border = new Border
            {
                Child = content,
                CornerRadius = new CornerRadius(8, 8, 0, 0),
                BorderThickness = isActive
                    ? new Thickness(1, 1, 1, 3)
                    : new Thickness(1, 1, 1, 0),
                BorderBrush = isActive ? Theme.Accent(_root) : Theme.Stroke(_root),
                Background = isActive ? Theme.Card(_root) : Theme.Layer(_root),
            };
            ToolTipService.SetToolTip(border, tab.FilePath ?? "無題のドキュメント");
            border.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(border).Properties.IsMiddleButtonPressed)
                    _ = CloseTabAsync(captured);
                else
                    SelectTab(captured);
            };
            _tabStrip.Children.Add(border);
        }

        var add = new Button
        {
            Content = "＋",
            FontSize = 13,
            Padding = new Thickness(8, 2, 8, 4),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(add, "新規ドキュメント (Ctrl+N)");
        AutomationProperties.SetName(add, "新規ドキュメント");
        add.Click += (_, _) => _ = NewDocumentAsync();
        _tabStrip.Children.Add(add);
    }

    private void SelectTab(EditorTab tab)
    {
        if (tab == _activeTab)
        {
            RefreshTabStrip();
            return;
        }
        _activeTab = tab;
        ClearGpuCache();
        ClearPreview();
        RefreshAll();
        RefreshTabStrip();
        _root.Focus(FocusState.Programmatic);
    }

    private void SwitchTab(int direction)
    {
        if (_tabs.Count < 2) return;
        var index = _tabs.IndexOf(_activeTab);
        var next = (index + direction + _tabs.Count) % _tabs.Count;
        SelectTab(_tabs[next]);
    }

    private async Task CloseTabAsync(EditorTab tab)
    {
        if (tab != _activeTab) SelectTab(tab);
        if (!await ConfirmDiscardIfDirtyAsync()) return;

        var index = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        if (_tabs.Count == 0)
        {
            var blank = new EditorTab(Document.CreateBlank(1280, 720, Rgba.White), null)
            {
                IsInitialBlank = true,
            };
            _tabs.Add(blank);
            _activeTab = blank;
            ClearGpuCache();
            RefreshAll();
            FitZoom();
        }
        else
        {
            _activeTab = _tabs[Math.Min(index, _tabs.Count - 1)];
            ClearGpuCache();
            RefreshAll();
        }
        RefreshTabStrip();
        _root.Focus(FocusState.Programmatic);
    }

    private MenuBar BuildMenuBar()
    {
        MenuFlyoutItem Item(string text, Action action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => action();
            return item;
        }

        var bar = new MenuBar { Background = new SolidColorBrush(Colors.Transparent) };

        var file = new MenuBarItem { Title = "ファイル" };
        file.Items.Add(Item("新規… (Ctrl+N)", () => _ = NewDocumentAsync()));
        file.Items.Add(Item("開く… (Ctrl+O)", () => _ = OpenAsync()));
        file.Items.Add(new MenuFlyoutSeparator());
        file.Items.Add(Item("保存 (Ctrl+S)", () => _ = SaveAsync()));
        file.Items.Add(Item("プロジェクトとして保存… (.aiep / .psd)", () => _ = SaveProjectAsAsync()));
        file.Items.Add(Item("画像として書き出し… (PNG/JPEG/BMP)", () => _ = ExportAsync()));
        file.Items.Add(new MenuFlyoutSeparator());
        file.Items.Add(Item("タブを閉じる (Ctrl+W)", () => _ = CloseTabAsync(_activeTab)));
        file.Items.Add(Item("終了", () => Close()));
        bar.Items.Add(file);

        var edit = new MenuBarItem { Title = "編集" };
        edit.Items.Add(Item("元に戻す (Ctrl+Z)", Undo));
        edit.Items.Add(Item("やり直し (Ctrl+Y)", Redo));
        edit.Items.Add(new MenuFlyoutSeparator());
        edit.Items.Add(Item("選択範囲をクリア (Delete)", ClearSelection));
        edit.Items.Add(Item("選択範囲を前景色で塗る", FillSelection));
        edit.Items.Add(Item("選択解除 (Esc)", () => { _doc.Selection = null; RefreshCanvas(); }));
        bar.Items.Add(edit);

        var image = new MenuBarItem { Title = "イメージ" };
        image.Items.Add(Item("画像サイズ変更…", () => _ = ResizeImageAsync()));
        image.Items.Add(Item("キャンバスサイズ変更…", () => _ = ResizeCanvasAsync()));
        image.Items.Add(new MenuFlyoutSeparator());
        image.Items.Add(Item("90°回転（右）", () => Execute(() => _doc.Rotate90(true))));
        image.Items.Add(Item("90°回転（左）", () => Execute(() => _doc.Rotate90(false))));
        image.Items.Add(Item("左右反転", () => Execute(() => _doc.Flip(true))));
        image.Items.Add(Item("上下反転", () => Execute(() => _doc.Flip(false))));
        image.Items.Add(new MenuFlyoutSeparator());
        image.Items.Add(Item("選択範囲で切り抜き", CropToSelection));
        bar.Items.Add(image);

        var layer = new MenuBarItem { Title = "レイヤー" };
        layer.Items.Add(Item("新規レイヤー", AddLayer));
        layer.Items.Add(Item("レイヤーを複製", () => Execute(() => _doc.DuplicateActiveLayer())));
        layer.Items.Add(Item("レイヤーを削除", DeleteLayer));
        layer.Items.Add(new MenuFlyoutSeparator());
        layer.Items.Add(Item("上へ移動", () => Execute(() => _doc.MoveActiveLayer(1))));
        layer.Items.Add(Item("下へ移動", () => Execute(() => _doc.MoveActiveLayer(-1))));
        layer.Items.Add(Item("下のレイヤーと結合", () => Execute(() => _doc.MergeDown())));
        layer.Items.Add(Item("画像を統合", () => Execute(() => _doc.Flatten())));
        layer.Items.Add(new MenuFlyoutSeparator());
        layer.Items.Add(Item("名前を変更…", () => _ = RenameLayerAsync()));
        bar.Items.Add(layer);

        var filter = new MenuBarItem { Title = "フィルター" };
        filter.Items.Add(Item("階調の反転", () => Execute(() => Filters.Invert(_doc))));
        filter.Items.Add(Item("グレースケール", () => Execute(() => Filters.Grayscale(_doc))));
        filter.Items.Add(Item("セピア", () => Execute(() => Filters.Sepia(_doc))));
        filter.Items.Add(new MenuFlyoutSeparator());
        filter.Items.Add(Item("明るさ・コントラスト…", () => _ = BrightnessContrastAsync()));
        filter.Items.Add(Item("色相・彩度…", () => _ = HueSaturationAsync()));
        filter.Items.Add(new MenuFlyoutSeparator());
        filter.Items.Add(Item("ぼかし…", () => _ = BlurAsync()));
        filter.Items.Add(Item("シャープ…", () => _ = SharpenAsync()));
        bar.Items.Add(filter);

        var view = new MenuBarItem { Title = "表示" };
        view.Items.Add(Item("拡大 (Ctrl+ホイール)", () => SetZoom(_zoom * 1.25)));
        view.Items.Add(Item("縮小", () => SetZoom(_zoom / 1.25)));
        view.Items.Add(Item("全体表示", FitZoom));
        view.Items.Add(Item("100%", () => SetZoom(1)));
        bar.Items.Add(view);

        return bar;
    }

    private Border BuildOptionsBar()
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Padding = new Thickness(10, 6, 10, 6),
        };
        _toolNameText = new TextBlock
        {
            Text = "ブラシ",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 64,
        };
        panel.Children.Add(_toolNameText);

        panel.Children.Add(OptionSlider("サイズ", 1, 200, _brushSize,
            v => _brushSize = v, v => $"{v:0}px"));
        panel.Children.Add(OptionSlider("不透明度", 1, 100, _brushOpacity * 100,
            v => _brushOpacity = v / 100, v => $"{v:0}%"));
        panel.Children.Add(OptionSlider("硬さ", 0, 100, _hardness * 100,
            v => _hardness = v / 100, v => $"{v:0}%"));
        panel.Children.Add(OptionSlider("許容値", 0, 255, _tolerance,
            v => _tolerance = (int)v, v => $"{v:0}"));

        var fillCheck = new CheckBox { Content = "図形を塗る", VerticalAlignment = VerticalAlignment.Center };
        fillCheck.Checked += (_, _) => _shapeFill = true;
        fillCheck.Unchecked += (_, _) => _shapeFill = false;
        panel.Children.Add(fillCheck);

        var zoomOut = new Button { Content = "−" };
        AutomationProperties.SetName(zoomOut, "ズームアウト");
        zoomOut.Click += (_, _) => SetZoom(_zoom / 1.25);
        var zoomIn = new Button { Content = "＋" };
        AutomationProperties.SetName(zoomIn, "ズームイン");
        zoomIn.Click += (_, _) => SetZoom(_zoom * 1.25);
        var fit = new Button { Content = "全体表示" };
        fit.Click += (_, _) => FitZoom();
        _zoomText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 52,
            FontFamily = new FontFamily("Consolas"),
        };
        panel.Children.Add(zoomOut);
        panel.Children.Add(_zoomText);
        panel.Children.Add(zoomIn);
        panel.Children.Add(fit);

        return Card(new ScrollViewer
        {
            Content = panel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        }, new Thickness(8, 4, 8, 4));
    }

    private StackPanel OptionSlider(string label, double min, double max, double value,
        Action<double> onChange, Func<double, string> format)
    {
        var valueText = new TextBlock
        {
            Text = format(value),
            FontSize = 12,
            MinWidth = 44,
            FontFamily = new FontFamily("Consolas"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            Width = 110,
            VerticalAlignment = VerticalAlignment.Center,
        };
        slider.ValueChanged += (_, e) =>
        {
            onChange(e.NewValue);
            valueText.Text = format(e.NewValue);
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(slider);
        panel.Children.Add(valueText);
        return panel;
    }

    private Border BuildToolbar()
    {
        var tools = new (Tool Tool, string Label, string Tip)[]
        {
            (Tool.Move, "移動", "移動ツール (V) — レイヤーをドラッグ"),
            (Tool.Select, "選択", "矩形選択 (M)"),
            (Tool.Brush, "ブラシ", "ブラシツール (B) — 右ドラッグで背景色"),
            (Tool.Pencil, "鉛筆", "鉛筆ツール (P)"),
            (Tool.Eraser, "消しゴム", "消しゴム (E)"),
            (Tool.Fill, "塗り", "塗りつぶし (G)"),
            (Tool.Eyedropper, "スポイト", "スポイト (I) — 右クリックで背景色"),
            (Tool.Line, "直線", "直線ツール (L)"),
            (Tool.Rectangle, "矩形", "矩形ツール (U)"),
            (Tool.Ellipse, "楕円", "楕円ツール (O)"),
            (Tool.Text, "文字", "文字ツール (T)"),
            (Tool.Hand, "手のひら", "手のひら (H / Space長押し) — Ctrl+Space+ドラッグで拡大縮小"),
        };

        var panel = new StackPanel { Spacing = 4, Padding = new Thickness(8) };
        foreach (var (tool, label, tip) in tools)
        {
            var content = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
            content.Children.Add(MakeToolIcon(tool));
            content.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            var button = new Button
            {
                Content = content,
                Width = 56,
                Height = 54,
                Padding = new Thickness(0, 4, 0, 4),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            ToolTipService.SetToolTip(button, tip);
            AutomationProperties.SetName(button, tip);
            var captured = tool;
            button.Click += (_, _) => SelectTool(captured);
            _toolButtons[tool] = button;
            panel.Children.Add(button);
        }

        return Card(new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        }, new Thickness(8, 0, 0, 8));
    }

    /// <summary>Vector line icon for a tool, drawn on a 22x22 canvas.</summary>
    private Canvas MakeToolIcon(Tool tool)
    {
        var canvas = new Canvas
        {
            Width = 22,
            Height = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
        };
        var shapes = new List<Shape>();
        _toolIconShapes[tool] = shapes;

        Shape Add(Shape shape, bool fill = false)
        {
            shape.StrokeThickness = 1.6;
            shape.StrokeLineJoin = PenLineJoin.Round;
            shape.StrokeStartLineCap = PenLineCap.Round;
            shape.StrokeEndLineCap = PenLineCap.Round;
            if (fill) shape.Tag = "fill";
            shapes.Add(shape);
            canvas.Children.Add(shape);
            return shape;
        }
        void Line(double x1, double y1, double x2, double y2) =>
            Add(new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 });
        void Poly(bool closed, params (double X, double Y)[] points)
        {
            var collection = new PointCollection();
            foreach (var (x, y) in points) collection.Add(new Point(x, y));
            Add(closed
                ? new Polygon { Points = collection }
                : new Polyline { Points = collection });
        }
        void Rect(double x, double y, double w, double h, bool dashed = false)
        {
            var rect = new Rectangle { Width = w, Height = h };
            if (dashed) rect.StrokeDashArray = new DoubleCollection { 3, 2 };
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            Add(rect);
        }
        void EllipseAt(double x, double y, double w, double h, bool fill = false)
        {
            var ellipse = new Ellipse { Width = w, Height = h };
            Canvas.SetLeft(ellipse, x);
            Canvas.SetTop(ellipse, y);
            Add(ellipse, fill);
        }

        switch (tool)
        {
            case Tool.Move:
                Line(11, 2, 11, 20); Line(2, 11, 20, 11);
                Poly(false, (7, 6), (11, 2), (15, 6));
                Poly(false, (7, 16), (11, 20), (15, 16));
                Poly(false, (6, 7), (2, 11), (6, 15));
                Poly(false, (16, 7), (20, 11), (16, 15));
                break;
            case Tool.Select:
                Rect(3, 5, 16, 12, dashed: true);
                break;
            case Tool.Brush:
                Line(19, 3, 12, 10);
                Poly(true, (10, 11), (13, 14), (9, 19), (5, 20), (6, 15));
                break;
            case Tool.Pencil:
                Poly(true, (4, 18), (5, 13), (15, 3), (19, 7), (9, 17));
                Line(5, 13, 9, 17);
                break;
            case Tool.Eraser:
                Poly(true, (5, 17), (13, 5), (19, 9), (14, 17));
                Line(3, 20, 19, 20);
                break;
            case Tool.Fill:
                Poly(true, (5, 9), (17, 9), (15, 19), (7, 19));
                Poly(false, (7, 9), (11, 3), (15, 9));
                EllipseAt(17.5, 14, 3.5, 4.5, fill: true);
                break;
            case Tool.Eyedropper:
                Poly(true, (13, 4), (18, 9), (9, 18), (6, 15));
                Line(15, 3, 19, 7);
                Line(7, 16, 4, 20);
                break;
            case Tool.Line:
                Line(5, 17, 17, 5);
                EllipseAt(2.5, 15.5, 4, 4, fill: true);
                EllipseAt(15.5, 2.5, 4, 4, fill: true);
                break;
            case Tool.Rectangle:
                Rect(3, 6, 16, 11);
                break;
            case Tool.Ellipse:
                EllipseAt(3, 5, 16, 12);
                break;
            case Tool.Text:
                Line(4, 5, 18, 5);
                Line(4, 5, 4, 8); Line(18, 5, 18, 8);
                Line(11, 5, 11, 18);
                Line(8, 18, 14, 18);
                break;
            case Tool.Hand:
                Poly(true, (7, 20), (7, 11), (9, 11), (9, 6), (11, 6), (11, 10),
                    (12, 5), (14, 5), (14, 10), (15, 7), (17, 7), (17, 13),
                    (19, 11), (20, 13), (17, 20));
                break;
        }
        return canvas;
    }

    private Border BuildRightPanel()
    {
        var outer = new StackPanel { Spacing = 8, Padding = new Thickness(8, 0, 8, 8) };
        var panel = new StackPanel { Spacing = 10, Padding = new Thickness(12) };

        panel.Children.Add(Header("\uE790", "カラー"));
        var colorArea = new Grid { Height = 72 };
        _bgSwatch = Swatch(_bg, 44, 44, foreground: false);
        _bgSwatch.HorizontalAlignment = HorizontalAlignment.Left;
        _bgSwatch.Margin = new Thickness(34, 26, 0, 0);
        _fgSwatch = Swatch(_fg, 44, 44, foreground: true);
        _fgSwatch.HorizontalAlignment = HorizontalAlignment.Left;
        _fgSwatch.Margin = new Thickness(4, 0, 0, 0);
        colorArea.Children.Add(_bgSwatch);
        colorArea.Children.Add(_fgSwatch);

        var swap = new Button { Content = "⇄", Margin = new Thickness(92, 0, 0, 0) };
        ToolTipService.SetToolTip(swap, "前景色と背景色を入れ替え (X)");
        AutomationProperties.SetName(swap, "前景色と背景色を入れ替え");
        swap.Click += (_, _) => SwapColors();
        var reset = new Button { Content = "白黒", Margin = new Thickness(140, 0, 0, 0) };
        ToolTipService.SetToolTip(reset, "初期色に戻す (D)");
        reset.Click += (_, _) => { _fg = Colors.Black; _bg = Colors.White; UpdateColorSwatches(); };
        colorArea.Children.Add(swap);
        colorArea.Children.Add(reset);
        panel.Children.Add(colorArea);
        panel.Children.Add(BuildColorWheel());

        _hexBox = new TextBox { PlaceholderText = "#RRGGBB（前景色）" };
        _hexBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && TryParseHex(_hexBox.Text, out var color))
            {
                _fg = color;
                UpdateColorSwatches();
            }
        };
        panel.Children.Add(_hexBox);
        panel.Children.Add(BuildSwatchGrid());
        outer.Children.Add(Card(panel, new Thickness(0)));

        panel = new StackPanel { Spacing = 10, Padding = new Thickness(12) };
        panel.Children.Add(Header("\uE81E", "レイヤー"));
        _blendBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var name in new[] { "通常", "乗算", "スクリーン", "オーバーレイ", "比較（暗）", "比較（明）" })
            _blendBox.Items.Add(name);
        _blendBox.SelectedIndex = 0;
        _blendBox.SelectionChanged += (_, _) =>
        {
            if (_refreshingLayers || _blendBox.SelectedIndex < 0) return;
            var mode = (BlendMode)_blendBox.SelectedIndex;
            if (_doc.ActiveLayer.Blend == mode) return;
            Execute(() => _doc.ActiveLayer.Blend = mode);
        };
        panel.Children.Add(_blendBox);

        var opacityRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        opacityRow.Children.Add(new TextBlock
        {
            Text = "不透明度",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _layerOpacitySlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = 100,
            Width = 150,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _layerOpacitySlider.ValueChanged += (_, e) =>
        {
            if (_refreshingLayers) return;
            _doc.ActiveLayer.Opacity = e.NewValue / 100;
            MarkDirty();
            RefreshCanvas();
        };
        opacityRow.Children.Add(_layerOpacitySlider);
        panel.Children.Add(opacityRow);

        _layersPanel = new StackPanel { Spacing = 2 };
        panel.Children.Add(_layersPanel);

        var layerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        layerButtons.Children.Add(SmallButton("新規", AddLayer, accent: true));
        layerButtons.Children.Add(SmallButton("複製", () => Execute(() => _doc.DuplicateActiveLayer())));
        layerButtons.Children.Add(SmallButton("削除", DeleteLayer));
        layerButtons.Children.Add(SmallButton("結合", () => Execute(() => _doc.MergeDown())));
        panel.Children.Add(layerButtons);
        outer.Children.Add(Card(panel, new Thickness(0)));

        return new Border
        {
            Child = new ScrollViewer { Content = outer, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            Background = new SolidColorBrush(Colors.Transparent),
        };
    }

    private static StackPanel Header(string glyph, string text)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(new FontIcon
        {
            Glyph = glyph,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
        });
        header.Children.Add(new TextBlock
        {
            Text = text,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return header;
    }

    private Button SmallButton(string label, Action action, bool accent = false)
    {
        var button = new Button
        {
            Content = label,
            Padding = new Thickness(8, 4, 8, 4),
            CornerRadius = new CornerRadius(6),
        };
        if (accent)
        {
            button.Background = Theme.Accent(_root);
            button.Foreground = new SolidColorBrush(Colors.White);
        }
        button.Click += (_, _) => action();
        return button;
    }

    private Border Swatch(Color color, double width, double height, bool foreground)
    {
        var border = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(width / 2),
            Background = new SolidColorBrush(color),
            BorderBrush = Theme.Stroke(_root),
            BorderThickness = new Thickness(1),
        };
        ToolTipService.SetToolTip(border, foreground ? "前景色（クリックで変更）" : "背景色（クリックで変更）");
        border.PointerPressed += (_, _) => ShowColorPicker(border, foreground);
        return border;
    }

    private Grid BuildSwatchGrid()
    {
        var presets = new[]
        {
            "#000000", "#404040", "#808080", "#C0C0C0", "#FFFFFF", "#FF0000", "#FF8000", "#FFFF00",
            "#80FF00", "#00C000", "#00FFFF", "#0080FF", "#0000FF", "#8000FF", "#FF00FF", "#FF8080",
            "#804000", "#FFC0CB", "#FFE4B5", "#ADFF2F", "#20B2AA", "#4682B4", "#6A5ACD", "#D2691E",
        };
        var grid = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
        for (var c = 0; c < 8; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var r = 0; r < 3; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var i = 0; i < presets.Length; i++)
        {
            TryParseHex(presets[i], out var color);
            var button = new Button
            {
                Background = new SolidColorBrush(color),
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(12),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            AutomationProperties.SetName(button, $"プリセットカラー {presets[i]}");
            var captured = color;
            button.Click += (_, _) => { _fg = captured; UpdateColorSwatches(); };
            button.RightTapped += (_, _) => { _bg = captured; UpdateColorSwatches(); };
            Grid.SetColumn(button, i % 8);
            Grid.SetRow(button, i / 8);
            grid.Children.Add(button);
        }
        return grid;
    }

    private void ShowColorPicker(FrameworkElement anchor, bool foreground)
    {
        var picker = new ColorPicker
        {
            Color = foreground ? _fg : _bg,
            ColorSpectrumShape = ColorSpectrumShape.Ring,
            IsAlphaEnabled = true,
            IsHexInputVisible = true,
        };
        picker.ColorChanged += (_, e) =>
        {
            if (foreground) _fg = e.NewColor;
            else _bg = e.NewColor;
            UpdateColorSwatches();
        };
        new Flyout { Content = picker }.ShowAt(anchor);
    }

    private void SwapColors()
    {
        (_fg, _bg) = (_bg, _fg);
        UpdateColorSwatches();
    }

    private void UpdateColorSwatches()
    {
        _fgSwatch.Background = new SolidColorBrush(_fg);
        _bgSwatch.Background = new SolidColorBrush(_bg);
        _hexBox.Text = $"#{_fg.R:X2}{_fg.G:X2}{_fg.B:X2}";
        SyncColorWheelFromForeground();
    }

    private static bool TryParseHex(string text, out Color color)
    {
        color = Colors.Black;
        var hex = text.Trim().TrimStart('#');
        if (hex.Length != 6 || !uint.TryParse(hex,
                System.Globalization.NumberStyles.HexNumber, null, out var value))
            return false;
        color = Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        return true;
    }

    // ---------- state / refresh ----------

    private void SelectTool(Tool tool)
    {
        _tool = tool;
        _toolNameText.Text = tool switch
        {
            Tool.Move => "移動",
            Tool.Select => "矩形選択",
            Tool.Brush => "ブラシ",
            Tool.Pencil => "鉛筆",
            Tool.Eraser => "消しゴム",
            Tool.Fill => "塗りつぶし",
            Tool.Eyedropper => "スポイト",
            Tool.Line => "直線",
            Tool.Rectangle => "矩形",
            Tool.Ellipse => "楕円",
            Tool.Text => "文字",
            Tool.Hand => "手のひら",
            _ => "",
        };
        HighlightToolButtons();
        _brushCursor.Visibility = Visibility.Collapsed;
        _root.Focus(FocusState.Programmatic);
    }

    private void HighlightToolButtons()
    {
        foreach (var (t, button) in _toolButtons)
        {
            var selected = t == _tool;
            button.Background = selected
                ? Theme.Accent(_root)
                : new SolidColorBrush(Colors.Transparent);
            button.Foreground = selected
                ? new SolidColorBrush(Colors.White)
                : Theme.PrimaryText(_root);
            if (_toolIconShapes.TryGetValue(t, out var shapes))
            {
                var brush = selected
                    ? new SolidColorBrush(Colors.White)
                    : Theme.PrimaryText(_root);
                foreach (var shape in shapes)
                {
                    shape.Stroke = brush;
                    if (shape.Tag as string == "fill") shape.Fill = brush;
                }
            }
        }
    }

    private void MarkDirty()
    {
        if (!_dirty)
        {
            _dirty = true;
            RefreshTabStrip();
        }
        UpdateTitle();
    }

    private void UpdateTitle()
    {
        var name = _filePath is null ? "無題" : System.IO.Path.GetFileName(_filePath);
        Title = $"AITool ImageEditor - {name}{(_dirty ? " *" : "")}";
    }

    /// <summary>Pushes history, runs a mutation, and refreshes everything.</summary>
    private void Execute(Action mutation, bool refreshLayers = true)
    {
        _history.Push(_doc);
        mutation();
        MarkDirty();
        RefreshAll(refreshLayers);
    }

    private void RefreshAll(bool refreshLayers = true)
    {
        _gpuUploadAll = true;
        RefreshCanvas();
        if (refreshLayers) RefreshLayers();
        UpdateStatus(null);
    }

    private void RefreshCanvas()
    {
        var displayWidth = _doc.Width * _zoom;
        var displayHeight = _doc.Height * _zoom;
        _canvasHost.Width = displayWidth;
        _canvasHost.Height = displayHeight;
        _canvasImage.Width = displayWidth;
        _canvasImage.Height = displayHeight;

        if (!_gpuFailed && _gpuCanvas is not null)
        {
            _gpuCanvas.Width = displayWidth;
            _gpuCanvas.Height = displayHeight;
            _gpuCanvas.Invalidate();
        }
        else
        {
            var pixels = _doc.Composite(checkerboard: true);
            if (_bitmap is null || _bitmap.PixelWidth != _doc.Width || _bitmap.PixelHeight != _doc.Height)
            {
                _bitmap = new WriteableBitmap(_doc.Width, _doc.Height);
                _canvasImage.Source = _bitmap;
            }
            using (var stream = _bitmap.PixelBuffer.AsStream())
            {
                stream.Position = 0;
                stream.Write(pixels, 0, pixels.Length);
            }
            _bitmap.Invalidate();
        }
        _overlay.Width = displayWidth;
        _overlay.Height = displayHeight;
        UpdateSelectionOverlay();
        UpdateCanvasFrame();
        _zoomText.Text = $"{_zoom * 100:0}%";
        UpdateTitle();
    }

    private void UpdateCanvasFrame()
    {
        if (_scroller is null || _canvasHost is null) return;
        _canvasFrame.Width = Math.Max(_scroller.ViewportWidth, _canvasHost.Width + 64);
        _canvasFrame.Height = Math.Max(_scroller.ViewportHeight, _canvasHost.Height + 64);
    }

    private void UpdateSelectionOverlay()
    {
        if (_doc.Selection is { } sel && !sel.IsEmpty)
        {
            _selectionRect.Visibility = Visibility.Visible;
            _selectionRect.Width = sel.Width * _zoom;
            _selectionRect.Height = sel.Height * _zoom;
            Canvas.SetLeft(_selectionRect, sel.X * _zoom);
            Canvas.SetTop(_selectionRect, sel.Y * _zoom);
        }
        else
        {
            _selectionRect.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshLayers()
    {
        _refreshingLayers = true;
        try
        {
            _layersPanel.Children.Clear();
            _layerRows.Clear();
            for (var i = _doc.Layers.Count - 1; i >= 0; i--)
            {
                var index = i;
                var layer = _doc.Layers[i];
                var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(8, 6, 8, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var visibility = new CheckBox
                {
                    IsChecked = layer.Visible,
                    MinWidth = 0,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ToolTipService.SetToolTip(visibility, "表示/非表示");
                AutomationProperties.SetName(visibility, $"{layer.Name} の表示/非表示");
                visibility.Checked += (_, _) => { layer.Visible = true; MarkDirty(); RefreshCanvas(); };
                visibility.Unchecked += (_, _) => { layer.Visible = false; MarkDirty(); RefreshCanvas(); };
                Grid.SetColumn(visibility, 0);
                row.Children.Add(visibility);

                var thumbnail = new Border
                {
                    Width = 44,
                    Height = 32,
                    CornerRadius = new CornerRadius(4),
                    BorderThickness = new Thickness(1),
                    BorderBrush = Theme.Stroke(_root),
                    Child = new Image
                    {
                        Source = MakeLayerThumbnail(layer),
                        Stretch = Stretch.Uniform,
                    },
                };
                Grid.SetColumn(thumbnail, 1);
                row.Children.Add(thumbnail);

                var name = new TextBlock
                {
                    Text = layer.Name,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetColumn(name, 2);
                row.Children.Add(name);

                var opacity = new TextBlock
                {
                    Text = $"{layer.Opacity * 100:0}%",
                    FontSize = 11,
                    FontFamily = new FontFamily("Consolas"),
                    Foreground = Theme.SecondaryText(_root),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(opacity, 3);
                row.Children.Add(opacity);

                var border = new Border
                {
                    Child = row,
                    CornerRadius = new CornerRadius(6),
                    Tag = index,
                };
                ApplyLayerRowStyle(border);
                ToolTipService.SetToolTip(border, "ドラッグで順番変更 / ダブルクリックで名前変更");
                var captured = border;
                border.PointerPressed += (_, e) => OnLayerRowPressed(captured, index, e);
                border.PointerMoved += (_, e) => OnLayerRowMoved(captured, e);
                border.PointerReleased += (_, e) => OnLayerRowReleased(captured, e);
                border.PointerCaptureLost += (_, _) => OnLayerRowCaptureLost(captured);
                border.DoubleTapped += (_, _) =>
                {
                    if (DateTime.UtcNow - _lastLayerDragEnd < TimeSpan.FromMilliseconds(400))
                        return;
                    _doc.ActiveIndex = index;
                    _ = RenameLayerAsync();
                };
                _layerRows.Add(border);
                _layersPanel.Children.Add(border);
            }

            _blendBox.SelectedIndex = (int)_doc.ActiveLayer.Blend;
            _layerOpacitySlider.Value = _doc.ActiveLayer.Opacity * 100;
        }
        finally
        {
            _refreshingLayers = false;
        }
    }

    private void ApplyLayerRowStyle(Border border)
    {
        var isActive = border.Tag is int index && index == _doc.ActiveIndex;
        border.BorderThickness = new Thickness(isActive ? 2 : 1);
        border.BorderBrush = isActive ? Theme.Accent(_root) : Theme.Stroke(_root);
        border.Background = isActive ? Theme.Layer(_root) : Theme.Card(_root);
    }

    private void OnLayerRowPressed(Border border, int index, PointerRoutedEventArgs e)
    {
        // Let the visibility checkbox handle its own presses.
        for (var source = e.OriginalSource as DependencyObject;
             source is not null;
             source = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(source))
        {
            if (source is CheckBox) return;
            if (source == border) break;
        }

        _doc.ActiveIndex = index;
        foreach (var row in _layerRows) ApplyLayerRowStyle(row);
        _refreshingLayers = true;
        _blendBox.SelectedIndex = (int)_doc.ActiveLayer.Blend;
        _layerOpacitySlider.Value = _doc.ActiveLayer.Opacity * 100;
        _refreshingLayers = false;
        UpdateStatus(null);

        _dragRow = border;
        _dragLayerIndex = index;
        _dragDisplayIndex = _layerRows.IndexOf(border);
        _dragStartY = e.GetCurrentPoint(_layersPanel).Position.Y;
        _dragRowHeight = border.ActualHeight > 0 ? border.ActualHeight : 46;
        _layerDragging = false;
        border.CapturePointer(e.Pointer);
    }

    private int LayerDropDisplayIndex(double deltaY)
    {
        var steps = (int)Math.Round(deltaY / (_dragRowHeight + 2));
        return Math.Clamp(_dragDisplayIndex + steps, 0, _layerRows.Count - 1);
    }

    private void OnLayerRowMoved(Border border, PointerRoutedEventArgs e)
    {
        if (_dragRow != border) return;
        var deltaY = e.GetCurrentPoint(_layersPanel).Position.Y - _dragStartY;
        if (!_layerDragging && Math.Abs(deltaY) < 6) return;
        _layerDragging = true;

        border.Opacity = 0.85;
        Canvas.SetZIndex(border, 1);
        border.RenderTransform = new TranslateTransform { Y = deltaY };

        var target = LayerDropDisplayIndex(deltaY);
        if (_dropIndicatorRow is not null && _dropIndicatorRow != _layerRows[target])
            ApplyLayerRowStyle(_dropIndicatorRow);
        _dropIndicatorRow = null;
        if (target != _dragDisplayIndex)
        {
            var indicator = _layerRows[target];
            indicator.BorderBrush = Theme.Accent(_root);
            indicator.BorderThickness = target < _dragDisplayIndex
                ? new Thickness(1, 3, 1, 1)
                : new Thickness(1, 1, 1, 3);
            _dropIndicatorRow = indicator;
        }
        e.Handled = true;
    }

    private void OnLayerRowReleased(Border border, PointerRoutedEventArgs e)
    {
        if (_dragRow != border) return;
        var deltaY = e.GetCurrentPoint(_layersPanel).Position.Y - _dragStartY;
        var wasDragging = _layerDragging;
        var targetDisplay = LayerDropDisplayIndex(deltaY);
        var fromIndex = _dragLayerIndex;
        _dragRow = null;
        _layerDragging = false;
        _dropIndicatorRow = null;
        border.ReleasePointerCapture(e.Pointer);

        if (!wasDragging) return;
        _lastLayerDragEnd = DateTime.UtcNow;
        var toIndex = _doc.Layers.Count - 1 - targetDisplay;
        if (toIndex != fromIndex)
            Execute(() => _doc.MoveLayer(fromIndex, toIndex));
        else
            RefreshLayers();
        e.Handled = true;
    }

    private void OnLayerRowCaptureLost(Border border)
    {
        if (_dragRow != border) return;
        _dragRow = null;
        if (_layerDragging)
        {
            _layerDragging = false;
            _dropIndicatorRow = null;
            RefreshLayers();
        }
    }

    /// <summary>Downscaled nearest-neighbor preview of a layer's pixels.</summary>
    private static WriteableBitmap MakeLayerThumbnail(Layer layer)
    {
        const int maxSize = 64;
        var scale = Math.Min(1.0, (double)maxSize / Math.Max(layer.Width, layer.Height));
        var width = Math.Max(1, (int)Math.Round(layer.Width * scale));
        var height = Math.Max(1, (int)Math.Round(layer.Height * scale));
        var bitmap = new WriteableBitmap(width, height);
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var sourceY = Math.Min(layer.Height - 1, (int)(y / scale));
            for (var x = 0; x < width; x++)
            {
                var sourceX = Math.Min(layer.Width - 1, (int)(x / scale));
                var source = (sourceY * layer.Width + sourceX) * 4;
                var dest = (y * width + x) * 4;
                Array.Copy(layer.Pixels, source, pixels, dest, 4);
            }
        }
        using (var stream = bitmap.PixelBuffer.AsStream())
            stream.Write(pixels, 0, pixels.Length);
        bitmap.Invalidate();
        return bitmap;
    }

    private void UpdateStatus(Point? docPoint)
    {
        var cursor = docPoint is { } p ? $"{(int)p.X}, {(int)p.Y}  |  " : "";
        _statusText.Text =
            $"{cursor}{_doc.Width}×{_doc.Height}  |  ズーム {_zoom * 100:0}%  |  " +
            $"レイヤー: {_doc.ActiveLayer.Name}（{_doc.ActiveIndex + 1}/{_doc.Layers.Count}）" +
            (_doc.Selection is { } sel ? $"  |  選択: {sel.Width}×{sel.Height}" : "");
    }

    // ---------- keyboard ----------

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var focused = FocusManager.GetFocusedElement(_root.XamlRoot);
        if (focused is TextBox or NumberBox or ColorPicker) return;

        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);
        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(CoreVirtualKeyStates.Down);

        // Holding Space temporarily switches to the hand tool (Ctrl+Space+drag zooms).
        if (e.Key == VirtualKey.Space)
        {
            if (_toolBeforeSpace is null && _tool != Tool.Hand)
            {
                _toolBeforeSpace = _tool;
                SelectTool(Tool.Hand);
            }
            e.Handled = true;
            return;
        }

        if (ctrl)
        {
            switch (e.Key)
            {
                case VirtualKey.Z: if (shift) Redo(); else Undo(); e.Handled = true; return;
                case VirtualKey.Y: Redo(); e.Handled = true; return;
                case VirtualKey.S: _ = SaveAsync(); e.Handled = true; return;
                case VirtualKey.O: _ = OpenAsync(); e.Handled = true; return;
                case VirtualKey.N: _ = NewDocumentAsync(); e.Handled = true; return;
                case VirtualKey.T: _ = NewDocumentAsync(); e.Handled = true; return;
                case VirtualKey.W: _ = CloseTabAsync(_activeTab); e.Handled = true; return;
                case VirtualKey.Tab: SwitchTab(shift ? -1 : 1); e.Handled = true; return;
                case VirtualKey.D: _doc.Selection = null; RefreshCanvas(); e.Handled = true; return;
            }
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.V: SelectToolFromShortcut(Tool.Move); break;
            case VirtualKey.M: SelectToolFromShortcut(Tool.Select); break;
            case VirtualKey.B: SelectToolFromShortcut(Tool.Brush); break;
            case VirtualKey.P: SelectToolFromShortcut(Tool.Pencil); break;
            case VirtualKey.E: SelectToolFromShortcut(Tool.Eraser); break;
            case VirtualKey.G: SelectToolFromShortcut(Tool.Fill); break;
            case VirtualKey.I: SelectToolFromShortcut(Tool.Eyedropper); break;
            case VirtualKey.L: SelectToolFromShortcut(Tool.Line); break;
            case VirtualKey.U: SelectToolFromShortcut(Tool.Rectangle); break;
            case VirtualKey.O: SelectToolFromShortcut(Tool.Ellipse); break;
            case VirtualKey.T: SelectToolFromShortcut(Tool.Text); break;
            case VirtualKey.H: SelectToolFromShortcut(Tool.Hand); break;
            case VirtualKey.X: SwapColors(); break;
            case VirtualKey.D: _fg = Colors.Black; _bg = Colors.White; UpdateColorSwatches(); break;
            case VirtualKey.Delete: ClearSelection(); break;
            case VirtualKey.Escape: _doc.Selection = null; RefreshCanvas(); break;
            default:
                // [ and ] adjust brush size (VK_OEM_4 / VK_OEM_6).
                if ((int)e.Key == 219) _brushSize = Math.Max(1, _brushSize - 2);
                else if ((int)e.Key == 221) _brushSize = Math.Min(200, _brushSize + 2);
                else return;
                break;
        }
        e.Handled = true;
    }

    private Tool? _toolBeforeSpace;

    private void SelectToolFromShortcut(Tool tool)
    {
        if (_toolBeforeSpace is not null)
            _toolBeforeSpace = tool;
        else
            SelectTool(tool);
    }

    private void OnKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Space || _toolBeforeSpace is null) return;
        SelectTool(_toolBeforeSpace.Value);
        _toolBeforeSpace = null;
        e.Handled = true;
    }

    private void Undo()
    {
        if (_history.Undo(_doc))
        {
            MarkDirty();
            RefreshAll();
        }
    }

    private void Redo()
    {
        if (_history.Redo(_doc))
        {
            MarkDirty();
            RefreshAll();
        }
    }
}
