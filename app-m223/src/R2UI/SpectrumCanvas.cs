using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KugouAvaloniaPlayer.Models;

namespace HuayuanPreview.R2;

public sealed class SpectrumCanvas : Control
{
    public static readonly StyledProperty<IBrush?> BarBrushProperty =
        AvaloniaProperty.Register<SpectrumCanvas, IBrush?>(nameof(BarBrush));
    public static readonly StyledProperty<Color> PinkProperty =
        AvaloniaProperty.Register<SpectrumCanvas, Color>(nameof(Pink));
    public static readonly StyledProperty<Color> BlueProperty =
        AvaloniaProperty.Register<SpectrumCanvas, Color>(nameof(Blue));

    public static readonly StyledProperty<bool> IsMutedProperty =
        AvaloniaProperty.Register<SpectrumCanvas, bool>(nameof(IsMuted));

    private const int FullBandCount = 96;
    private const int OpacityLevels = 7;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(32) };
    private VisualizerBandState[]? source;
    private IImmutableBrush[]? palette;
    private IImmutableBrush? silhouetteFill;
    private IPen? silhouetteRidge;
    private Window? owner;
    private bool playing;

    public IBrush? BarBrush { get => GetValue(BarBrushProperty); set => SetValue(BarBrushProperty, value); }
    public Color Pink { get => GetValue(PinkProperty); set => SetValue(PinkProperty, value); }
    public Color Blue { get => GetValue(BlueProperty); set => SetValue(BlueProperty, value); }
    public bool Wide { get; set; }
    public bool Silhouette { get; set; }
    public bool IsMuted { get => GetValue(IsMutedProperty); set => SetValue(IsMutedProperty, value); }

    static SpectrumCanvas() => AffectsRender<SpectrumCanvas>(BarBrushProperty, BoundsProperty, IsMutedProperty);

    public SpectrumCanvas()
    {
        clock.Tick += (_, _) =>
        {
            if (CanUpdate) InvalidateVisual();
            else clock.Stop();
        };
        EffectiveViewportChanged += (_, _) => UpdateClock();
    }

    internal void SetSource(VisualizerBandState[]? bars)
    {
        source = bars;
        UpdateClock();
        InvalidateVisual();
    }

    internal void SetPlaying(bool value)
    {
        if (playing == value) return;
        playing = value;
        UpdateClock();
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        owner = TopLevel.GetTopLevel(this) as Window;
        if (owner != null) owner.PropertyChanged += OwnerChanged;
        UpdateClock();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (owner != null) owner.PropertyChanged -= OwnerChanged;
        owner = null;
        clock.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PinkProperty || change.Property == BlueProperty)
        {
            palette = null;
            silhouetteFill = null;
            silhouetteRidge = null;
            InvalidateVisual();
        }
        else if (change.Property == IsVisibleProperty)
            UpdateClock();
    }

    private void OwnerChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == Window.WindowStateProperty) UpdateClock();
    }

    private bool CanUpdate => playing && source != null && this.IsAttachedToVisualTree() &&
        IsEffectivelyVisible && owner is { IsVisible: true, WindowState: not WindowState.Minimized } &&
        !DesignTokens.ShaderDegrade;

    private void UpdateClock()
    {
        if (CanUpdate) clock.Start();
        else clock.Stop();
    }

    public override void Render(DrawingContext context)
    {
        if (source == null || Bounds.Width < 2 || Bounds.Height < 2) return;
        var animated = playing && !DesignTokens.ShaderDegrade;
        if (Silhouette)
        {
            RenderSilhouette(context, animated && !IsMuted);
            return;
        }

        var count = Math.Min(Math.Max(1, (int)(Bounds.Width / 2)), Wide ? FullBandCount : 48);
        var step = Bounds.Width / count;
        var brush = BarBrush;
        var colors = Wide ? palette ??= CreatePalette(Pink, Blue) : null;
        if (brush == null && colors == null) return;

        for (var i = 0; i < count; i++)
        {
            var level = animated ? BandLevel(source, i, count) : 0;
            var height = 2 + level * (Bounds.Height - 2);
            var fill = colors == null ? brush : colors[i * FullBandCount / count * OpacityLevels +
                (int)Math.Round(level * (OpacityLevels - 1))];
            context.DrawRectangle(fill, null, new Rect((i + .19) * step, Bounds.Height - height, step * .62, height));
        }
    }

    private static double BandLevel(VisualizerBandState[] bands, int index, int count)
    {
        var peak = 6d;
        var end = (index + 1) * bands.Length / count;
        for (var band = index * bands.Length / count; band < end; band++)
            peak = Math.Max(peak, bands[band].Height);
        return Math.Clamp((peak - 6) / 122, 0, 1);
    }

    private void RenderSilhouette(DrawingContext context, bool animated)
    {
        var width = Bounds.Width;
        var bottom = Bounds.Height;
        silhouetteFill ??= HorizontalGradient(DesignTokens.SpectrumFillOpacity);
        silhouetteRidge ??= new ImmutablePen(HorizontalGradient(DesignTokens.SpectrumRidgeOpacity), 1);
        if (!animated)
        {
            context.DrawRectangle(silhouetteFill, null, new Rect(0, bottom - 2, width, 2));
            return;
        }

        Span<Point> points = stackalloc Point[FullBandCount];
        var step = width / (points.Length - 1);
        for (var index = 0; index < points.Length; index++)
        {
            var level = BandLevel(source!, index, points.Length);
            points[index] = new Point(index * step, (1 - level) * (bottom - 2));
        }

        var area = new StreamGeometry();
        using (var path = area.Open())
        {
            path.BeginFigure(new Point(0, bottom), true);
            path.LineTo(points[0]);
            WriteCurve(path, points);
            path.LineTo(new Point(width, bottom));
            path.EndFigure(true);
        }
        context.DrawGeometry(silhouetteFill, null, area);
        var ridge = new StreamGeometry();
        using (var path = ridge.Open())
        {
            path.BeginFigure(points[0], false);
            WriteCurve(path, points);
            path.EndFigure(false);
        }
        context.DrawGeometry(null, silhouetteRidge, ridge);
    }

    private static void WriteCurve(StreamGeometryContext path, ReadOnlySpan<Point> points)
    {
        for (var index = 0; index < points.Length - 1; index++)
        {
            var before = points[Math.Max(0, index - 1)];
            var start = points[index];
            var end = points[index + 1];
            var after = points[Math.Min(points.Length - 1, index + 2)];
            path.CubicBezierTo(start + (end - before) / 6, end - (after - start) / 6, end);
        }
    }

    private IImmutableBrush HorizontalGradient(double opacity) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        Opacity = opacity,
        GradientStops = [new(Pink, 0), new(Blue, 1)]
    }.ToImmutable();

    private static IImmutableBrush[] CreatePalette(Color pink, Color blue)
    {
        var colors = new IImmutableBrush[FullBandCount * OpacityLevels];
        for (var i = 0; i < FullBandCount; i++)
        {
            var mix = i / (double)(FullBandCount - 1);
            byte Blend(byte a, byte b) => (byte)Math.Round(a + (b - a) * mix);
            var hue = Color.FromRgb(Blend(pink.R, blue.R), Blend(pink.G, blue.G), Blend(pink.B, blue.B));
            for (var level = 0; level < OpacityLevels; level++)
                colors[i * OpacityLevels + level] = new ImmutableSolidColorBrush(hue, .10 + .01 * level);
        }
        return colors;
    }
}
