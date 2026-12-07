using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Level5.AudioTool.Gui;

internal static class UiPalette
{
    internal const string DefaultSeed = "#C7ADFF";

    internal static void Apply(Color seed)
    {
        if (Application.Current is not { } application)
            return;

        var light = Luminance(seed) > .72;
        var black = Color.FromRgb(19, 18, 22);
        var white = Color.FromRgb(250, 249, 252);
        var foreground = light ? black : white;
        var background = light ? white : black;
        var canvas = Blend(background, seed, .06);
        var accent = seed;
        for (var step = 0; step < 10 && Contrast(accent, canvas) < 4.5; step++)
            accent = Blend(accent, foreground, .2);
        var hover = Blend(accent, foreground, .09);
        var pressed = Blend(accent, canvas, .08);
        application.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
        Set("CanvasBrush", canvas);
        Set("PanelBrush", Blend(canvas, foreground, .035));
        Set("InsetBrush", Blend(canvas, foreground, .018));
        Set("ControlBrush", Blend(canvas, accent, .13));
        Set("DividerBrush", Blend(canvas, foreground, .23));
        Set("TextBrush", foreground);
        Set("MutedBrush", Blend(foreground, canvas, .25));
        Set("AccentBrush", accent);
        Set("AccentTextBrush", Contrast(accent, white) >= Contrast(accent, black) ? white : black);
        Set("AccentHoverBrush", hover);
        Set("AccentPressedBrush", pressed);
        Set("SelectionBrush", Blend(canvas, accent, .24));
        application.Resources["WaveOverlayBrush"] = new SolidColorBrush(accent, .16);
        Set("DestructiveBrush", light ? Color.FromRgb(151, 34, 55) : Color.FromRgb(246, 168, 183));
        application.Resources["SystemAccentColor"] = accent;

        void Set(string key, Color value) => application.Resources[key] = new SolidColorBrush(value);
    }

    private static Color Blend(Color from, Color to, double weight) =>
        Color.FromRgb(Channel(from.R, to.R, weight), Channel(from.G, to.G, weight), Channel(from.B, to.B, weight));

    private static double Contrast(Color left, Color right)
    {
        var a = Luminance(left);
        var b = Luminance(right);
        return (System.Math.Max(a, b) + .05) / (System.Math.Min(a, b) + .05);
    }

    private static double Luminance(Color color) => .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);

    private static double Linear(byte value)
    {
        var channel = value / 255d;
        return channel <= .04045 ? channel / 12.92 : System.Math.Pow((channel + .055) / 1.055, 2.4);
    }

    private static byte Channel(byte from, byte to, double weight) =>
        (byte)System.Math.Round(from + (to - from) * weight);
}
