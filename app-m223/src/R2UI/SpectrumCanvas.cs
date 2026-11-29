using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace HuayuanPreview.R2;

public sealed class SpectrumCanvas : Control
{
    public static readonly StyledProperty<Color> PinkProperty =
        AvaloniaProperty.Register<SpectrumCanvas, Color>(nameof(Pink));
    public static readonly StyledProperty<Color> BlueProperty =
        AvaloniaProperty.Register<SpectrumCanvas, Color>(nameof(Blue));

    public static readonly StyledProperty<bool> IsMutedProperty =
        AvaloniaProperty.Register<SpectrumCanvas, bool>(nameof(IsMuted));

    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(32) };
    private BassSpectrumSource? source;
    private SpectrumBands? bands;
    private IImmutableBrush? silhouetteFill;
    private IPen? silhouetteRidge;
    private Window? owner;
    private bool playing;

    public Color Pink { get => GetValue(PinkProperty); set => SetValue(PinkProperty, value); }
    public Color Blue { get => GetValue(BlueProperty); set => SetValue(BlueProperty, value); }
    public bool Silhouette { get; set; }
    public bool IsMuted { get => GetValue(IsMutedProperty); set => SetValue(IsMutedProperty, value); }

    static SpectrumCanvas() => AffectsRender<SpectrumCanvas>(BoundsProperty, IsMutedProperty);

    public SpectrumCanvas()
    {
        clock.Tick += (_, _) =>
        {
            if (CanUpdate)
            {
                ReadSpectrum();
                InvalidateVisual();
            }
            else clock.Stop();
        };
        EffectiveViewportChanged += (_, _) => UpdateClock();
    }

    internal void SetSource(BassSpectrumSource? input, int count)
    {
        source = input;
        bands = input == null ? null : new SpectrumBands(count);
        UpdateClock();
        InvalidateVisual();
    }

    internal void SetPlaying(bool value)
    {
        if (playing == value) return;
        playing = value;
        if (!value) bands?.Clear();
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
            silhouetteFill = null;
            silhouetteRidge = null;
            InvalidateVisual();
        }
        else if (change.Property == IsVisibleProperty)
        {
            if (!IsVisible) bands?.Clear();
            UpdateClock();
        }
        else if (change.Property == IsMutedProperty && IsMuted)
            bands?.Clear();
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

    private void ReadSpectrum()
    {
        if (bands == null || IsMuted) return;
        if (source == null || !source.TryRead(out var magnitudes, out var frequency, out var changedChannel))
        {
            bands.Clear();
            return;
        }
        if (changedChannel) bands.Clear();
        bands.Update(magnitudes, frequency);
    }

    public override void Render(DrawingContext context)
    {
        if (!Silhouette || bands == null || Bounds.Width < DesignTokens.SpectrumMinimumHeight ||
            Bounds.Height < DesignTokens.SpectrumMinimumHeight) return;
        RenderSilhouette(context, bands.Levels, playing && !IsMuted && !DesignTokens.ShaderDegrade);
    }

    private void RenderSilhouette(DrawingContext context, ReadOnlySpan<double> levels, bool animated)
    {
        var width = Bounds.Width;
        var bottom = Bounds.Height;
        silhouetteFill ??= HorizontalGradient(DesignTokens.SpectrumFillOpacity);
        silhouetteRidge ??= new ImmutablePen(HorizontalGradient(DesignTokens.SpectrumRidgeOpacity), DesignTokens.SpectrumRidgeWidth);
        var minimum = DesignTokens.SpectrumMinimumHeight;
        if (!animated)
        {
            context.DrawRectangle(silhouetteFill, null, new Rect(0, bottom - minimum, width, minimum));
            return;
        }

        Span<Point> points = stackalloc Point[levels.Length];
        var step = width / (points.Length - 1);
        for (var index = 0; index < points.Length; index++)
        {
            var level = levels[index];
            points[index] = new Point(index * step, (1 - level) * (bottom - minimum));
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

}
