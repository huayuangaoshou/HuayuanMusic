using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaLyrics;

namespace HuayuanPreview.R2;

// The two brushes share one shaped line and one viewport position.
internal sealed partial class DesktopLyricLine : Control
{
    private static readonly IBrush SungBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0,0,RelativeUnit.Relative),
        EndPoint = new RelativePoint(1,0,RelativeUnit.Relative),
        GradientStops = new() { new(DesignTokens.LyricRose, 0), new(DesignTokens.LyricIris, .5), new(DesignTokens.LyricSky, 1) }
    };
    private static readonly IBrush DeepHighlight = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        GradientStops = new() { new(DesignTokens.AccentStrong, 0), new(DesignTokens.BrandIris, .5), new(DesignTokens.BrandBlue, 1) }
    };
    private IBrush highlightBrush = SungBrush;
    private IBrush edgeBrush = new SolidColorBrush(DesignTokens.DesktopLyricShadow, .68);
    private double edgeScale = 1;
    private const double FadeBand = 28;
    // Keep the contrast edge attached to the glyphs, never the window or line rectangle.
    private static readonly IEffect WideShadow = new DropShadowEffect { BlurRadius = 5, OffsetX = 0, OffsetY = 1,
        Opacity = .48, Color = DesignTokens.DesktopLyricShadow };
    private Geometry? glyphs;
    private Pen? outline;
    private IBrush foreground;
    private DropShadowEffect? glow;
    private string text = "";
    private IReadOnlyList<LyricWord> words = [];
    private TextLayout? normal;
    private Rect inkBounds;
    private LinearGradientBrush? edgeMask;
    private double edgeMaskWidth;
    private (double Start, double End, double Left, double Right)[] timings = [];
    private double start;
    private double duration;
    private double position;
    private double fontSize;
    private FontFamily? family;

    internal DesktopLyricLine(IBrush foreground)
    {
        this.foreground = foreground;
        HorizontalAlignment = HorizontalAlignment.Center;
    }

    internal bool Secondary { get; init; }
    internal bool HasText => text.Length > 0;
    internal double TextWidth => normal?.Width ?? 0;
    internal Size InkSize => new(Math.Min(inkBounds.Width, MaxWidth), inkBounds.Height);
    private Point TextOrigin => new(HorizontalOffset - inkBounds.X, -inkBounds.Y);
    private double LineProgress => duration > 0 ? Math.Clamp((position - start) / duration, 0, 1) : 0;
    internal double HorizontalOffset => GetHorizontalOffset(inkBounds, Bounds.Width, LineProgress, SungWidth);

    private static double GetHorizontalOffset(Rect ink, double width, double progress, double sungWidth)
    {
        if (ink.Width <= width || progress <= .10) return 0;
        var travel = ink.Width - width + 24;
        var timeline = travel * Math.Clamp((progress - .10) / .75, 0, 1);
        // Catch up to fast-sung words before the highlight reaches the right edge.
        var follow = (sungWidth - ink.X - width * .44) * Math.Clamp((progress - .10) / .15, 0, 1);
        return -Math.Clamp(Math.Max(timeline, follow), 0, travel);
    }

    internal double SungWidth => GetSungWidth(timings, position, TextWidth * LineProgress);

    private static double GetSungWidth((double Start, double End, double Left, double Right)[] spans,
        double position, double sweep) => SampleWords(spans, position, sweep, 0).Width;

    // Sample from audio time only: pause, resume and reverse seeks need no animation state.
    private static (double Width, double Left, double Right, double Lift) SampleWords(
        (double Start, double End, double Left, double Right)[] spans, double position, double sweep, double amplitude)
    {
        if (spans.Length == 0) return (sweep, 0, 0, 0);
        double width = 0;
        foreach (var word in spans)
        {
            if (position < word.Start) break;
            if (position < word.End)
            {
                double duration = word.End - word.Start;
                double t = (position - word.Start) / duration;
                double edge = Math.Max(width, word.Left + (word.Right - word.Left) * t);
                // Suppress flicker on very short syllables. Smoothstep has zero velocity at both ends.
                if (amplitude <= 0 || duration <= .10 || word.Right <= word.Left) return (edge, 0, 0, 0);
                double phase = Math.Min(t, 1 - t) * 2;
                double lift = amplitude * Math.Min(1, (duration - .10) / .16) * phase * phase * (3 - 2 * phase);
                return (edge, word.Left, word.Right, lift);
            }
            width = Math.Max(width, word.Right);
        }
        return (width, 0, 0, 0);
    }

    internal void SetAppearance(Color textColor, Color glowColor, double glowOpacity, WallpaperTone tone, bool clarity)
    {
        var light = tone == WallpaperTone.Light;
        highlightBrush = light ? DeepHighlight : SungBrush;
        edgeBrush = light ? new SolidColorBrush(Colors.White, .95) :
            new SolidColorBrush(DesignTokens.DesktopLyricShadow, tone switch
            {
                WallpaperTone.Busy => .96, WallpaperTone.Dark when !clarity => .36, _ => clarity ? .94 : .68
            });
        edgeScale = clarity || tone == WallpaperTone.Busy ? 1.6 : light ? 1.25 : 1;
        foreground = new SolidColorBrush(textColor);
        var opacity = Math.Clamp(glowOpacity, 0, 1);
        glow = opacity > 0
            ? new DropShadowEffect { Color = glowColor, Opacity = opacity, BlurRadius = 7, OffsetX = 0, OffsetY = 0 }
            : null;
        Rebuild();
    }

    internal void SetFont(FontFamily fontFamily, double size)
    {
        if (Equals(family, fontFamily) && fontSize == size) return;
        family = fontFamily;
        fontSize = size;
        Rebuild();
    }

    internal void SetLine(string? value, double lineStart = 0, double lineDuration = 0,
        IReadOnlyList<LyricWord>? wordTimings = null)
    {
        var singleLine = (value ?? "").ReplaceLineEndings(" ").Trim();
        var newWords = wordTimings ?? [];
        bool shapeChanged = singleLine != text || (lineDuration > 0) != (duration > 0) ||
            !ReferenceEquals(words, newWords) || (UsesComposition && (start != lineStart || duration != lineDuration));
        text = singleLine;
        start = lineStart;
        duration = lineDuration;
        animationEnd = start + duration;
        words = newWords;
        IsVisible = HasText;
        if (shapeChanged) Rebuild();
        else InvalidateVisual();
        foreach (var timing in timings) animationEnd = Math.Max(animationEnd, timing.End);
    }

    internal bool NeedsFrames(double seconds) => HasText && duration > 0 && seconds < animationEnd;
    private double animationEnd;

    internal void SetPosition(double seconds)
    {
        if (position == seconds) return;
        position = seconds;
        if (duration > 0) InvalidateVisual();
    }

    private void Rebuild()
    {
        normal?.Dispose();
        normal = null;
        glyphs = null;
        inkBounds = default;
        timings = [];
        if (HasText && family != null)
        {
            var typeface = new Typeface(family, weight: Secondary ? FontWeight.Medium : FontWeight.Bold);
            normal = new TextLayout(text, typeface, fontSize, foreground, textWrapping: TextWrapping.NoWrap);
            glyphs = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                typeface, fontSize, foreground).BuildGeometry(default);
            inkBounds = glyphs?.Bounds ?? default;
            outline = new Pen(edgeBrush,
                Math.Clamp(fontSize * .065, 1.25, 2.5) * edgeScale, lineJoin: PenLineJoin.Round);
            var spans = new List<(double, double, double, double)>();
            int cursor = 0;
            foreach (var word in words)
            {
                var wordText = word.Text.ReplaceLineEndings(" ").Trim();
                if (wordText.Length == 0) continue;
                int index = text.IndexOf(wordText, cursor, StringComparison.Ordinal);
                if (index < 0) continue;
                cursor = index + wordText.Length;
                double left = normal.HitTestTextPosition(index).X;
                double right = cursor == text.Length ? TextWidth : normal.HitTestTextPosition(cursor).X;
                spans.Add((word.Start.TotalSeconds, (word.Start + word.Duration).TotalSeconds, left, right));
            }
            timings = spans.ToArray();
        }
        InvalidateMeasure();
        InvalidateVisual();
        if (composedVisual == null) return;
        publishedViewport = default;
        if (normal == null) composedVisual.SendHandlerMessage(ClearFrame);
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(InkSize.Width, availableSize.Width), InkSize.Height);

    protected override Size ArrangeOverride(Size finalSize)
    {
        PublishFrame(finalSize);
        return base.ArrangeOverride(finalSize);
    }

    public override void Render(DrawingContext context)
    {
        if (normal == null || UsesComposition) return;
        var viewport = new Rect(Bounds.Size);
        if (viewport.Width <= 0 || viewport.Height <= 0) return;
        if (inkBounds.Width > viewport.Width)
        {
            using (context.PushOpacityMask(GetEdgeMask(viewport.Width), viewport))
                DrawLine(context, viewport);
        }
        else
        {
            DrawLine(context, viewport);
        }
    }

    private IBrush GetEdgeMask(double width)
    {
        if (edgeMask is not null && edgeMaskWidth == width) return edgeMask;

        edgeMaskWidth = width;
        return edgeMask = CreateEdgeMask(width);
    }

    private static LinearGradientBrush CreateEdgeMask(double width)
    {
        double fade = Math.Min(FadeBand / width, .5);
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            [
                new(Colors.Transparent, 0),
                new(Colors.White, fade),
                new(Colors.White, 1 - fade),
                new(Colors.Transparent, 1)
            ]
        };
    }

    private void DrawLine(DrawingContext context, Rect viewport)
    {
        var origin = TextOrigin;
        DrawNormal(context, viewport.Inflate(DesktopLyricWindow.ShadowGutter), origin);
        if (duration <= 0) return;
        double right = Math.Clamp(origin.X + SungWidth, 0, viewport.Width);
        if (right <= 0) return;
        using (context.PushClip(new Rect(0, 0, right, viewport.Height)))
            DrawGlyphs(context, origin, highlightBrush);
    }

    private void DrawGlyphs(DrawingContext context, Point origin, IBrush brush, Pen? pen = null)
    {
        if (glyphs == null) return;
        using (context.PushTransform(Matrix.CreateTranslation(origin.X, origin.Y)))
            context.DrawGeometry(brush, pen, glyphs);
    }

    private void DrawNormal(DrawingContext context, Rect viewport, Point origin)
    {
        using (context.PushEffect(glow ?? WideShadow, viewport))
            DrawGlyphs(context, origin, foreground, outline);
        DrawGlyphs(context, origin, foreground);
    }
}
