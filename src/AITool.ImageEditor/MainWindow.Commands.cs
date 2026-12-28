using System.Runtime.InteropServices.WindowsRuntime;
using AITool.ImageEditor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace AITool.ImageEditor;

public sealed partial class MainWindow
{
    // ---------- simple commands ----------

    private void AddLayer()
    {
        var name = $"レイヤー {_doc.Layers.Count + 1}";
        Execute(() => _doc.AddLayer(name));
    }

    private void DeleteLayer()
    {
        if (_doc.Layers.Count <= 1)
        {
            _ = ShowMessageAsync("最後のレイヤーは削除できません。");
            return;
        }
        Execute(() => _doc.DeleteActiveLayer());
    }

    private void ClearSelection() => Execute(() => Painting.Clear(_doc), refreshLayers: false);

    private void FillSelection()
    {
        if (_doc.Selection is not { } sel)
        {
            _ = ShowMessageAsync("選択範囲がありません。矩形選択ツールで範囲を選んでください。");
            return;
        }
        Execute(() => Painting.FillRect(_doc, sel, FgRgba, _brushOpacity), refreshLayers: false);
    }

    private void CropToSelection()
    {
        if (_doc.Selection is not { } sel)
        {
            _ = ShowMessageAsync("選択範囲がありません。矩形選択ツールで範囲を選んでください。");
            return;
        }
        Execute(() => _doc.Crop(sel));
        FitZoom();
    }

    // ---------- dialogs ----------

    private async Task ShowMessageAsync(string message)
    {
        var dialog = new ContentDialog
        {
            Title = "AITool ImageEditor",
            Content = message,
            CloseButtonText = "OK",
            XamlRoot = _root.XamlRoot,
        };
        await dialog.ShowAsync();
    }

    private async Task<bool> ConfirmDiscardIfDirtyAsync()
    {
        if (!_dirty) return true;
        var dialog = new ContentDialog
        {
            Title = "未保存の変更があります",
            Content = "現在の画像の変更を保存しますか？",
            PrimaryButtonText = "保存する",
            SecondaryButtonText = "保存しない",
            CloseButtonText = "キャンセル",
            XamlRoot = _root.XamlRoot,
        };
        var result = await dialog.ShowAsync();
        return result switch
        {
            ContentDialogResult.Primary => await SaveAsync(),
            ContentDialogResult.Secondary => true,
            _ => false,
        };
    }

    private async Task NewDocumentAsync()
    {
        var widthBox = new NumberBox { Header = "幅 (px)", Value = 1280, Minimum = 1, Maximum = 20000 };
        var heightBox = new NumberBox { Header = "高さ (px)", Value = 720, Minimum = 1, Maximum = 20000 };
        var backgroundBox = new ComboBox { Header = "背景" };
        backgroundBox.Items.Add("白");
        backgroundBox.Items.Add("透明");
        backgroundBox.Items.Add("黒");
        backgroundBox.SelectedIndex = 0;

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(widthBox);
        panel.Children.Add(heightBox);
        panel.Children.Add(backgroundBox);

        var dialog = new ContentDialog
        {
            Title = "新規画像",
            Content = panel,
            PrimaryButtonText = "作成",
            CloseButtonText = "キャンセル",
            XamlRoot = _root.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var background = backgroundBox.SelectedIndex switch
        {
            1 => Rgba.Transparent,
            2 => Rgba.Black,
            _ => Rgba.White,
        };
        ReplaceDocument(
            Document.CreateBlank((int)widthBox.Value, (int)heightBox.Value, background), null);
    }

    private async Task<(int Width, int Height)?> ShowSizeDialogAsync(string title)
    {
        var widthBox = new NumberBox { Header = "幅 (px)", Value = _doc.Width, Minimum = 1, Maximum = 20000 };
        var heightBox = new NumberBox { Header = "高さ (px)", Value = _doc.Height, Minimum = 1, Maximum = 20000 };
        var keepAspect = new CheckBox { Content = "縦横比を固定", IsChecked = true };
        var aspect = (double)_doc.Width / _doc.Height;
        var updating = false;
        widthBox.ValueChanged += (_, e) =>
        {
            if (updating || keepAspect.IsChecked != true || double.IsNaN(e.NewValue)) return;
            updating = true;
            heightBox.Value = Math.Max(1, Math.Round(e.NewValue / aspect));
            updating = false;
        };
        heightBox.ValueChanged += (_, e) =>
        {
            if (updating || keepAspect.IsChecked != true || double.IsNaN(e.NewValue)) return;
            updating = true;
            widthBox.Value = Math.Max(1, Math.Round(e.NewValue * aspect));
            updating = false;
        };

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(widthBox);
        panel.Children.Add(heightBox);
        panel.Children.Add(keepAspect);

        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = "適用",
            CloseButtonText = "キャンセル",
            XamlRoot = _root.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        if (double.IsNaN(widthBox.Value) || double.IsNaN(heightBox.Value)) return null;
        return ((int)widthBox.Value, (int)heightBox.Value);
    }

    private async Task ResizeImageAsync()
    {
        if (await ShowSizeDialogAsync("画像サイズ変更") is not { } size) return;
        Execute(() => _doc.ResizeImage(size.Width, size.Height));
        FitZoom();
    }

    private async Task ResizeCanvasAsync()
    {
        if (await ShowSizeDialogAsync("キャンバスサイズ変更") is not { } size) return;
        Execute(() => _doc.ResizeCanvas(size.Width, size.Height));
        FitZoom();
    }

    private async Task RenameLayerAsync()
    {
        var textBox = new TextBox { Text = _doc.ActiveLayer.Name, Header = "レイヤー名" };
        var dialog = new ContentDialog
        {
            Title = "名前を変更",
            Content = textBox,
            PrimaryButtonText = "変更",
            CloseButtonText = "キャンセル",
            XamlRoot = _root.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (string.IsNullOrWhiteSpace(textBox.Text)) return;
        Execute(() => _doc.ActiveLayer.Name = textBox.Text.Trim());
    }

    /// <summary>
    /// Filter dialog with sliders and live preview on the active layer.
    /// Cancel restores the original pixels; OK records one history entry.
    /// </summary>
    private async Task RunFilterDialogAsync(string title,
        (string Label, double Min, double Max, double Value)[] sliders,
        Action<double[]> apply)
    {
        var layer = _doc.ActiveLayer;
        var original = (byte[])layer.Pixels.Clone();
        var values = sliders.Select(s => s.Value).ToArray();

        void Preview()
        {
            Array.Copy(original, layer.Pixels, original.Length);
            apply(values);
            RefreshCanvas();
        }

        var panel = new StackPanel { Spacing = 8, MinWidth = 320 };
        for (var i = 0; i < sliders.Length; i++)
        {
            var index = i;
            var (label, min, max, value) = sliders[i];
            var valueText = new TextBlock { Text = $"{value:0}", MinWidth = 40 };
            var slider = new Slider { Minimum = min, Maximum = max, Value = value, Width = 200 };
            slider.ValueChanged += (_, e) =>
            {
                values[index] = e.NewValue;
                valueText.Text = $"{e.NewValue:0}";
                Preview();
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock { Text = label, MinWidth = 110, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(slider);
            row.Children.Add(valueText);
            panel.Children.Add(row);
        }

        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = "適用",
            CloseButtonText = "キャンセル",
            XamlRoot = _root.XamlRoot,
        };
        Preview();
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            // Rebuild the pre-filter state so history captures it, then reapply.
            Array.Copy(original, layer.Pixels, original.Length);
            _history.Push(_doc);
            apply(values);
            MarkDirty();
            RefreshCanvas();
        }
        else
        {
            Array.Copy(original, layer.Pixels, original.Length);
            RefreshCanvas();
        }
    }

    private Task BrightnessContrastAsync() => RunFilterDialogAsync(
        "明るさ・コントラスト",
        new[] { ("明るさ", -100.0, 100.0, 0.0), ("コントラスト", -100.0, 100.0, 0.0) },
        v => Filters.BrightnessContrast(_doc, v[0] / 100, v[1] / 100));

    private Task HueSaturationAsync() => RunFilterDialogAsync(
        "色相・彩度",
        new[]
        {
            ("色相", -180.0, 180.0, 0.0),
            ("彩度", -100.0, 100.0, 0.0),
            ("明度", -100.0, 100.0, 0.0),
        },
        v => Filters.HueSaturation(_doc, v[0], v[1] / 100, v[2] / 100));

    private Task BlurAsync() => RunFilterDialogAsync(
        "ぼかし",
        new[] { ("半径", 1.0, 20.0, 3.0) },
        v => Filters.Blur(_doc, (int)v[0]));

    private Task SharpenAsync() => RunFilterDialogAsync(
        "シャープ",
        new[] { ("量", 0.0, 200.0, 100.0) },
        v => Filters.Sharpen(_doc, v[0] / 100));

    // ---------- text tool ----------

    private async Task AddTextAsync(int docX, int docY)
    {
        var textBox = new TextBox
        {
            Header = "テキスト",
            AcceptsReturn = true,
            MinWidth = 320,
            MinHeight = 72,
        };
        var sizeBox = new NumberBox { Header = "フォントサイズ", Value = 48, Minimum = 8, Maximum = 512 };
        var boldCheck = new CheckBox { Content = "太字" };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(textBox);
        panel.Children.Add(sizeBox);
        panel.Children.Add(boldCheck);

        var dialog = new ContentDialog
        {
            Title = "文字を入力",
            Content = panel,
            PrimaryButtonText = "配置",
            CloseButtonText = "キャンセル",
            XamlRoot = _root.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (string.IsNullOrEmpty(textBox.Text) || double.IsNaN(sizeBox.Value)) return;

        try
        {
            var (width, height, mask) = await RenderTextMaskAsync(
                textBox.Text, sizeBox.Value, boldCheck.IsChecked == true);
            if (width <= 0 || height <= 0) return;
            Execute(() => Painting.StampMask(_doc, docX, docY, width, height, mask,
                FgRgba, _brushOpacity), refreshLayers: false);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync($"文字の描画に失敗しました。\n{ex.Message}");
        }
    }

    /// <summary>Renders text off-screen and returns its alpha coverage mask.</summary>
    private async Task<(int Width, int Height, byte[] Mask)> RenderTextMaskAsync(
        string text, double fontSize, bool bold)
    {
        var textBlock = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = bold
                ? Microsoft.UI.Text.FontWeights.Bold
                : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        _hiddenHost.Children.Add(textBlock);
        try
        {
            textBlock.Measure(new Size(10000, 10000));
            var width = Math.Max(1, (int)Math.Ceiling(textBlock.DesiredSize.Width));
            var height = Math.Max(1, (int)Math.Ceiling(textBlock.DesiredSize.Height));
            textBlock.Width = width;
            textBlock.Height = height;
            textBlock.Arrange(new Rect(0, 0, width, height));
            _root.UpdateLayout();

            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(textBlock, width, height);
            var buffer = await bitmap.GetPixelsAsync();
            var pixels = buffer.ToArray();
            var mask = new byte[width * height];
            for (var i = 0; i < mask.Length; i++)
                mask[i] = pixels[i * 4 + 3];
            return (width, height, mask);
        }
        finally
        {
            _hiddenHost.Children.Remove(textBlock);
        }
    }

    // ---------- file operations ----------

    /// <summary>
    /// Opens a document in a new tab (reusing the untouched initial blank tab
    /// for the first document) and makes it active.
    /// </summary>
    private void ReplaceDocument(Document doc, string? filePath)
    {
        if (_tabs.Count == 1 && _activeTab.IsInitialBlank && !_activeTab.Dirty)
        {
            _activeTab.IsInitialBlank = false;
            _doc = doc;
            _filePath = filePath;
            _dirty = false;
            _history.Clear();
            ClearGpuCache();
            RefreshAll();
            RefreshTabStrip();
            FitZoom();
            return;
        }

        var tab = new EditorTab(doc, filePath);
        _tabs.Add(tab);
        _activeTab = tab;
        ClearGpuCache();
        RefreshAll();
        RefreshTabStrip();
        FitZoom();
    }

    private IntPtr WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    private async Task OpenAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
        };
        foreach (var ext in new[]
                 { ".aiep", ".psd", ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff" })
            picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);

        // Multiple files can be selected; each opens in its own tab.
        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;
        var errors = new List<string>();
        foreach (var file in files)
        {
            try
            {
                var doc = file.FileType.Equals(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase)
                    ? await ImageFileIo.OpenProjectAsync(file)
                    : file.FileType.Equals(PsdFile.Extension, StringComparison.OrdinalIgnoreCase)
                        ? await ImageFileIo.OpenPsdAsync(file)
                        : await ImageFileIo.OpenImageAsync(file);
                ReplaceDocument(doc, file.Path);
            }
            catch (Exception ex)
            {
                errors.Add($"{file.Name}: {ex.Message}");
            }
        }
        if (errors.Count > 0)
            await ShowMessageAsync($"開けなかったファイルがあります。\n{string.Join("\n", errors)}");
    }

    private async Task<bool> SaveAsync()
    {
        if (_filePath is null) return await SaveProjectAsAsync();
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(_filePath);
            if (_filePath.EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
                await ImageFileIo.SaveProjectAsync(_doc, file);
            else if (_filePath.EndsWith(PsdFile.Extension, StringComparison.OrdinalIgnoreCase))
                await ImageFileIo.SavePsdAsync(_doc, file);
            else
                await ImageFileIo.ExportAsync(_doc, file);
            _dirty = false;
            UpdateTitle();
            RefreshTabStrip();
            return true;
        }
        catch (Exception ex)
        {
            await ShowMessageAsync($"保存できませんでした。\n{ex.Message}");
            return false;
        }
    }

    private async Task<bool> SaveProjectAsAsync()
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            SuggestedFileName = _filePath is null
                ? "無題"
                : Path.GetFileNameWithoutExtension(_filePath),
        };
        picker.FileTypeChoices.Add("AITool ImageEditor プロジェクト",
            new List<string> { ProjectFile.Extension });
        picker.FileTypeChoices.Add("Photoshop ドキュメント",
            new List<string> { PsdFile.Extension });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);

        var file = await picker.PickSaveFileAsync();
        if (file is null) return false;
        try
        {
            if (file.FileType.Equals(PsdFile.Extension, StringComparison.OrdinalIgnoreCase))
                await ImageFileIo.SavePsdAsync(_doc, file);
            else
                await ImageFileIo.SaveProjectAsync(_doc, file);
            _filePath = file.Path;
            _dirty = false;
            UpdateTitle();
            RefreshTabStrip();
            return true;
        }
        catch (Exception ex)
        {
            await ShowMessageAsync($"保存できませんでした。\n{ex.Message}");
            return false;
        }
    }

    private async Task ExportAsync()
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            SuggestedFileName = _filePath is null
                ? "無題"
                : Path.GetFileNameWithoutExtension(_filePath),
        };
        picker.FileTypeChoices.Add("PNG 画像", new List<string> { ".png" });
        picker.FileTypeChoices.Add("JPEG 画像", new List<string> { ".jpg" });
        picker.FileTypeChoices.Add("BMP 画像", new List<string> { ".bmp" });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);

        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        try
        {
            await ImageFileIo.ExportAsync(_doc, file);
            await ShowMessageAsync($"書き出しました: {file.Name}");
        }
        catch (Exception ex)
        {
            await ShowMessageAsync($"書き出せませんでした。\n{ex.Message}");
        }
    }
}
