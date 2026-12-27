using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AITool.ImageEditor;

/// <summary>
/// Resolves Fluent theme brushes for code-built UI. Theme resources are looked
/// up in the application theme dictionaries for the element's actual theme so
/// the chrome follows the Windows light/dark setting live; the supplied
/// dark/light colors are fallbacks when a key cannot be resolved.
/// </summary>
internal static class Theme
{
    public static Brush Brush(FrameworkElement context, string key, Color dark, Color light)
    {
        if (TryFindThemeBrush(context, key) is { } brush)
            return brush;
        return new SolidColorBrush(context.ActualTheme == ElementTheme.Dark ? dark : light);
    }

    public static Brush Card(FrameworkElement context) => Brush(context,
        "CardBackgroundFillColorDefaultBrush",
        Color.FromArgb(255, 43, 43, 43), Color.FromArgb(255, 249, 249, 249));

    public static Brush Layer(FrameworkElement context) => Brush(context,
        "LayerFillColorDefaultBrush",
        Color.FromArgb(255, 58, 58, 58), Color.FromArgb(255, 243, 243, 243));

    public static Brush Stroke(FrameworkElement context) => Brush(context,
        "CardStrokeColorDefaultBrush",
        Color.FromArgb(255, 69, 69, 69), Color.FromArgb(255, 229, 229, 229));

    public static Brush Accent(FrameworkElement context) => Brush(context,
        "AccentFillColorDefaultBrush",
        Color.FromArgb(255, 15, 108, 189), Color.FromArgb(255, 15, 108, 189));

    public static Brush PrimaryText(FrameworkElement context) => Brush(context,
        "TextFillColorPrimaryBrush",
        Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 27, 27, 27));

    public static Brush SecondaryText(FrameworkElement context) => Brush(context,
        "TextFillColorSecondaryBrush",
        Color.FromArgb(255, 207, 207, 207), Color.FromArgb(255, 97, 97, 97));

    /// <summary>Neutral surround behind the canvas, gray in both themes.</summary>
    public static Brush CanvasSurround(FrameworkElement context) =>
        new SolidColorBrush(context.ActualTheme == ElementTheme.Dark
            ? Color.FromArgb(255, 32, 32, 32)
            : Color.FromArgb(255, 230, 230, 230));

    private static Brush? TryFindThemeBrush(FrameworkElement context, string key)
    {
        var themeName = context.ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        return FindInDictionary(Application.Current.Resources, themeName, key);
    }

    private static Brush? FindInDictionary(ResourceDictionary dictionary, string themeName, string key)
    {
        foreach (var name in new[] { themeName, "Default" })
        {
            if (dictionary.ThemeDictionaries.TryGetValue(name, out var themed)
                && themed is ResourceDictionary themedDictionary
                && themedDictionary.TryGetValue(key, out var value)
                && value is Brush brush)
                return brush;
        }
        foreach (var merged in dictionary.MergedDictionaries)
        {
            if (FindInDictionary(merged, themeName, key) is { } found)
                return found;
        }
        return null;
    }
}
