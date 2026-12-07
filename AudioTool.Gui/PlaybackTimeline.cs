using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Level5.AudioTool.Gui;

public sealed class PlaybackTimeline : Control
{
    public const double RulerHeight = 24;

    public static readonly StyledProperty<int> TotalSamplesProperty =
        AvaloniaProperty.Register<PlaybackTimeline, int>(nameof(TotalSamples));

    public static readonly StyledProperty<int> PlayheadSampleProperty =
        AvaloniaProperty.Register<PlaybackTimeline, int>(nameof(PlayheadSample));

    public static readonly StyledProperty<int> LoopStartProperty =
        AvaloniaProperty.Register<PlaybackTimeline, int>(nameof(LoopStart));

    public static readonly StyledProperty<int> LoopEndProperty =
        AvaloniaProperty.Register<PlaybackTimeline, int>(nameof(LoopEnd));

    public static readonly StyledProperty<bool> HasLoopProperty =
        AvaloniaProperty.Register<PlaybackTimeline, bool>(nameof(HasLoop));

    public static readonly StyledProperty<double[]> PeaksProperty =
        AvaloniaProperty.Register<PlaybackTimeline, double[]>(nameof(Peaks), Array.Empty<double>());

    public static readonly StyledProperty<int> SampleRateProperty =
        AvaloniaProperty.Register<PlaybackTimeline, int>(nameof(SampleRate));

    private static IBrush ThemeBrush(string key, IBrush fallback) =>
        Application.Current?.Resources.TryGetResource(key, null, out var resource) == true && resource is IBrush brush
            ? brush : fallback;

    private static readonly Typeface RulerTypeface = new("avares://Avalonia.Fonts.Inter/Assets#Inter");

    public int TotalSamples
    {
        get => GetValue(TotalSamplesProperty);
        set => SetValue(TotalSamplesProperty, value);
    }

    public int PlayheadSample
    {
        get => GetValue(PlayheadSampleProperty);
        set => SetValue(PlayheadSampleProperty, value);
    }

    public int LoopStart
    {
        get => GetValue(LoopStartProperty);
        set => SetValue(LoopStartProperty, value);
    }

    public int LoopEnd
    {
        get => GetValue(LoopEndProperty);
        set => SetValue(LoopEndProperty, value);
    }

    public bool HasLoop
    {
        get => GetValue(HasLoopProperty);
        set => SetValue(HasLoopProperty, value);
    }

    public double[] Peaks
    {
        get => GetValue(PeaksProperty);
        set => SetValue(PeaksProperty, value);
    }

    public int SampleRate
    {
        get => GetValue(SampleRateProperty);
        set => SetValue(SampleRateProperty, value);
    }

    internal static string FormatClock(double seconds)
    {
        var milliseconds = (long)Math.Round(seconds * 1000);
        return $"{milliseconds / 60000}:{milliseconds / 1000 % 60:00}.{milliseconds % 1000:000}";
    }

    public PlaybackTimeline()
    {
        ClipToBounds = true;
    }

    static PlaybackTimeline()
    {
        AffectsRender<PlaybackTimeline>(
            TotalSamplesProperty,
            PlayheadSampleProperty,
            LoopStartProperty,
            LoopEndProperty,
            HasLoopProperty,
            SampleRateProperty,
            PeaksProperty);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var bounds = Bounds;
        var width = bounds.Width;
        var height = bounds.Height;
        if (width <= 1 || height <= 1)
        {
            return;
        }

        var rulerHeight = RulerHeight;
        var clipTop = rulerHeight + 2;
        var clipHeight = Math.Max(16, height - clipTop - 2);
        var clipRect = new Rect(0.5, clipTop, Math.Max(0, width - 1), clipHeight);

        context.FillRectangle(ThemeBrush("ControlBrush", Brushes.DimGray), new Rect(0, 0, width, rulerHeight));
        DrawRuler(context, width, rulerHeight, height);

        DrawWaveform(context, clipRect);

        if (TotalSamples > 0)
        {
            var playheadX = SampleToX(PlayheadSample, width);
            context.FillRectangle(ThemeBrush("WaveOverlayBrush", Brushes.Transparent), new Rect(0, clipTop, Math.Clamp(playheadX, 0, width), clipHeight));
            if (playheadX >= 0 && playheadX <= width)
                context.DrawLine(new Pen(ThemeBrush("TextBrush", Brushes.White), 2), new Point(playheadX, 0), new Point(playheadX, height));

            if (HasLoop && LoopEnd > LoopStart)
            {
                DrawLoopRegion(context, width, rulerHeight, clipTop, clipHeight);
            }
        }
    }

    public int XToSample(double x)
    {
        if (TotalSamples <= 0 || Bounds.Width <= 0)
        {
            return 0;
        }

        return (int)Math.Round(Math.Clamp(x, 0, Bounds.Width) / Bounds.Width * TotalSamples);
    }

    public double SampleToX(int sample)
    {
        return SampleToX(sample, Bounds.Width);
    }

    private void DrawRuler(DrawingContext context, double width, double rulerHeight, double height)
    {
        const int majorDivisions = 4;
        var gridPen = new Pen(ThemeBrush("DividerBrush", Brushes.Gray));
        var minorStep = Math.Max(6, width / 96);
        for (var x = 0.0; x <= width; x += minorStep)
        {
            context.DrawLine(gridPen, new Point(x, rulerHeight - 5), new Point(x, rulerHeight));
        }

        for (var i = 0; i <= majorDivisions; i++)
        {
            var x = width * i / majorDivisions;
            context.DrawLine(gridPen, new Point(x, 0), new Point(x, height));
            if (TotalSamples <= 0)
                continue;

            var sample = TotalSamples * (i / (double)majorDivisions);
            var label = SampleRate > 0 ? FormatClock(sample / SampleRate) : $"{sample:0}";
            var text = new FormattedText(
                label,
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                RulerTypeface,
                10,
                ThemeBrush("MutedBrush", Brushes.White));
            context.DrawText(text, new Point(Math.Clamp(x + 3, 0, Math.Max(0, width - text.Width - 2)), 0));
        }
    }

    private void DrawWaveform(DrawingContext context, Rect clipRect)
    {
        var peaks = Peaks;
        var wavePen = new Pen(ThemeBrush("AccentBrush", Brushes.MediumPurple));
        var centerY = clipRect.Center.Y;
        var maxHalfHeight = Math.Max(3, clipRect.Height * 0.38);
        if (peaks.Length == 0)
        {
            context.DrawLine(wavePen, new Point(clipRect.Left, centerY), new Point(clipRect.Right, centerY));
            return;
        }

        var columns = Math.Max(1, (int)Math.Floor(clipRect.Width));
        for (var i = 0; i < columns; i++)
        {
            var peakIndex = Math.Clamp((int)(i / Math.Max(1, clipRect.Width) * peaks.Length), 0, peaks.Length - 1);
            var amplitude = Math.Clamp(peaks[peakIndex], 0, 1);
            var halfHeight = Math.Max(1, amplitude * maxHalfHeight);
            var x = clipRect.Left + i + 0.5;
            context.DrawLine(wavePen, new Point(x, centerY - halfHeight), new Point(x, centerY + halfHeight));
        }
    }

    private void DrawLoopRegion(DrawingContext context, double width, double rulerHeight, double clipTop, double clipHeight)
    {
        var startX = SampleToX(LoopStart, width);
        var endX = SampleToX(LoopEnd, width);
        var rect = new Rect(startX, clipTop, Math.Max(1, endX - startX), clipHeight);

        context.FillRectangle(ThemeBrush("WaveOverlayBrush", Brushes.Transparent), rect);
        context.DrawRectangle(new Pen(ThemeBrush("AccentBrush", Brushes.MediumPurple)), rect);

        DrawLoopHandle(context, startX, rulerHeight, true);
        DrawLoopHandle(context, endX, rulerHeight, false);
    }

    private static void DrawLoopHandle(DrawingContext context, double x, double rulerHeight, bool start)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            if (start)
            {
                ctx.BeginFigure(new Point(x, rulerHeight + 1), true);
                ctx.LineTo(new Point(x + 18, rulerHeight + 1));
                ctx.LineTo(new Point(x + 10, rulerHeight + 9));
            }
            else
            {
                ctx.BeginFigure(new Point(x, rulerHeight + 1), true);
                ctx.LineTo(new Point(x - 18, rulerHeight + 1));
                ctx.LineTo(new Point(x - 10, rulerHeight + 9));
            }
            ctx.EndFigure(true);
        }

        context.DrawGeometry(ThemeBrush("AccentBrush", Brushes.MediumPurple), null, geometry);
        context.DrawLine(new Pen(ThemeBrush("AccentBrush", Brushes.MediumPurple)), new Point(x, rulerHeight), new Point(x, 1000));
    }

    private double SampleToX(int sample, double width)
    {
        if (TotalSamples <= 0 || width <= 0)
        {
            return 0;
        }

        return Math.Clamp(sample, 0, TotalSamples) / (double)TotalSamples * width;
    }
}
