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
    private IImmutableBrush? echoFill;
    private IPen? echoRidge;
    private IPen? halo;
    private double phase;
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
            silhouetteRidge = echoRidge = halo = null;
            echoFill = null;
            InvalidateVisual();
        }
        else if (change.Property == IsVisibleProperty)
        {
            if (!IsVisible) bands?.Clear();
            UpdateClock();
        }
        else if (change.Property == IsMutedProperty)
        {
            if (IsMuted) bands?.Clear();
            UpdateClock();
        }
    }

    private void OwnerChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == Window.WindowStateProperty) UpdateClock();
    }

    private bool CanUpdate => playing && !IsMuted && source != null && this.IsAttachedToVisualTree() &&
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
        phase = (phase + .018 + .038 * bands.Levels[bands.Levels.Length / 8]) % Math.Tau;
    }

    public override void Render(DrawingContext context)
    {
        if (!Silhouette || bands == null || Bounds.Width < DesignTokens.SpectrumMinimumHeight ||
            Bounds.Height < DesignTokens.SpectrumMinimumHeight) return;
        if (playing && !IsMuted && !DesignTokens.ShaderDegrade)
            RenderSilhouette(context, bands.Levels, bands.Echo);
    }

    private void RenderSilhouette(DrawingContext context, ReadOnlySpan<double> levels, ReadOnlySpan<double> echo)
    {
        double peak = 0;
        foreach (var level in levels) peak = Math.Max(peak, level);
        if (peak < .005) return;
        silhouetteFill ??= HorizontalGradient(.20);
        echoFill ??= HorizontalGradient(.115);
        silhouetteRidge ??= new ImmutablePen(HorizontalGradient(.85), 1.45);
        echoRidge ??= new ImmutablePen(HorizontalGradient(.47), 1);
        halo ??= new ImmutablePen(HorizontalGradient(.09), 6);
        using var fade = context.PushOpacity(Math.Min(1, peak * 4));
        DrawRibbon(context, echo, true);
        DrawRibbon(context, levels, false);
    }

    private void DrawRibbon(DrawingContext context, ReadOnlySpan<double> levels, bool behind)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        var count = Math.Clamp((int)(width / 32), 24, 72);
        Span<Point> top = stackalloc Point[count];
        Span<Point> lower = stackalloc Point[count];
        var radius = behind ? 10 : 5;
        for (int i = 0; i < count; i++)
        {
            double t = (double)i / (count - 1);
            double x = t * width;
            double angle = Math.Tau * t;
            double envelope = Math.Sin(Math.PI * t);
            // Smooth in frequency space so resizing never changes which notes drive a crest.
            double bin = t * (levels.Length - 1);
            double power = 0, weights = 0;
            for (int j = Math.Max(0, (int)bin - radius); j <= Math.Min(levels.Length - 1, bin + radius); j++)
            {
                double weight = Math.Max(0, radius - Math.Abs(bin - j));
                power += levels[j] * weight;
                weights += weight;
            }
            double energy = power / weights;
            double sway = behind ? Math.Sin(angle * 1.6 + phase + 1.4) : Math.Sin(angle * 1.9 - phase);
            double lift = .16 + .10 * envelope + (.48 * energy + .13 * sway) * (.45 + .55 * envelope);
            double y = height * (1 - lift);
            double fold = Math.Sin(angle * 1.45 + (behind ? -phase : phase) + .4);
            top[i] = new Point(x, y);
            var thickness = Math.Min(envelope * (.08 + .21 * energy), Math.Min(lift, 1 - lift) * .85);
            lower[count - 1 - i] = new Point(x, y + height * thickness * fold);
        }

        var ribbon = new StreamGeometry();
        using (var path = ribbon.Open())
        {
            path.BeginFigure(top[0], true);
            WriteCurve(path, top);
            WriteCurve(path, lower);
            path.EndFigure(true);
        }
        context.DrawGeometry(behind ? echoFill : silhouetteFill, null, ribbon);
        var ridge = new StreamGeometry();
        using (var path = ridge.Open())
        {
            path.BeginFigure(top[0], false);
            WriteCurve(path, top);
            path.EndFigure(false);
        }
        if (!behind) context.DrawGeometry(null, halo, ridge);
        context.DrawGeometry(null, behind ? echoRidge : silhouetteRidge, ridge);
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
        GradientStops = [new(Color.FromArgb(0, Pink.R, Pink.G, Pink.B), 0),
            new(Pink, .16), new(Blue, .84), new(Color.FromArgb(0, Blue.R, Blue.G, Blue.B), 1)]
    }.ToImmutable();

}
