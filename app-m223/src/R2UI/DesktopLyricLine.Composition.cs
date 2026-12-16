using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;

namespace HuayuanPreview.R2;

internal sealed partial class DesktopLyricLine
{
    private static readonly object ClearFrame = new();
    private CompositionCustomVisual? composedVisual;
    private Size publishedViewport;
    private double publishedScale;

    internal bool AnimateInComposition { get; init; }
    internal bool UsesComposition => composedVisual != null;

    internal readonly record struct PlaybackClock(double Position, long Timestamp, bool Running, bool ReduceMotion)
    {
        internal double Now => Position + (Running ? Stopwatch.GetElapsedTime(Timestamp).TotalSeconds : 0);
    }

    internal void PublishClock(PlaybackClock clock) => composedVisual?.SendHandlerMessage(clock);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!AnimateInComposition || DesignTokens.ShaderDegrade ||
            ElementComposition.GetElementVisual(this) is not { } host) return;

        composedVisual = host.Compositor.CreateCustomVisual(new LineRenderer());
        ElementComposition.SetElementChildVisual(this, composedVisual);
        PublishFrame(Bounds.Size);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (composedVisual != null)
        {
            composedVisual.SendHandlerMessage(ClearFrame);
            ElementComposition.SetElementChildVisual(this, null);
            composedVisual = null;
            publishedViewport = default;
        }
        base.OnDetachedFromVisualTree(e);
    }

    private void PublishFrame(Size size)
    {
        if (composedVisual == null || normal == null || size.Width <= 0 || size.Height <= 0) return;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        if (publishedViewport == size && publishedScale == scale) return;

        const double gutter = DesktopLyricWindow.ShadowGutter;
        var pixels = new PixelSize((int)Math.Ceiling((inkBounds.Width + 2 * gutter) * scale),
            (int)Math.Ceiling((inkBounds.Height + 2 * gutter) * scale));
        var dpi = new Vector(96 * scale, 96 * scale);
        var origin = new Point(gutter - inkBounds.X, gutter - inkBounds.Y);
        var baseImage = new RenderTargetBitmap(pixels, dpi);
        RenderTargetBitmap? highlight = null;
        try
        {
            // On scaled Windows displays a platform effect can alter the bitmap context DPI transform.
            // Draw the fill on a fresh context, aligned with the independently rasterized highlight.
            using (var shadow = baseImage.CreateDrawingContext())
            using (shadow.PushEffect(glow ?? WideShadow, new Rect(baseImage.Size)))
                DrawGlyphs(shadow, origin, foreground, outline);
            using (var fill = baseImage.CreateDrawingContext(clear: false))
                DrawGlyphs(fill, origin, foreground);
            if (duration > 0)
            {
                highlight = new RenderTargetBitmap(pixels, dpi);
                using var context = highlight.CreateDrawingContext();
                DrawGlyphs(context, origin, highlightBrush);
            }

            var frame = new LineFrame(baseImage, highlight, new Rect(size), inkBounds, TextWidth, start,
                duration, timings, Secondary ? 0 : Math.Clamp(fontSize * .085, 1.5, 3), inkBounds.Width > size.Width ? CreateEdgeMask(size.Width).ToImmutable() : null);
            // The compositor clips at the visual boundary. Include the shadow in the surface,
            // but leave scrolling and progress measured in the original ink coordinates.
            composedVisual.Offset = new Vector3D(-gutter, -gutter, 0);
            composedVisual.Size = new Vector(size.Width + 2 * gutter, size.Height + 2 * gutter);
            composedVisual.SendHandlerMessage(frame);
            publishedViewport = size;
            publishedScale = scale;
        }
        catch
        {
            baseImage.Dispose();
            highlight?.Dispose();
            throw;
        }
    }

    private sealed record LineFrame(RenderTargetBitmap Normal, RenderTargetBitmap? Sung, Rect Viewport,
        Rect Ink, double TextWidth, double Start, double Duration,
        (double Start, double End, double Left, double Right)[] Timings, double Amplitude, IImmutableBrush? Mask) : IDisposable
    {
        internal double End { get; } = Timings.Aggregate(Start + Duration, (end, word) => Math.Max(end, word.End));

        public void Dispose()
        {
            Normal.Dispose();
            Sung?.Dispose();
        }
    }

    private sealed class LineRenderer : CompositionCustomVisualHandler
    {
        private static readonly TimeSpan FrameInterval = TimeSpan.FromSeconds(1d / 36);
        private LineFrame? frame;
        private PlaybackClock clock;
        private TimeSpan nextFrame;
        private bool requested;
        private double offset;
        private double sungRight;
        private double lift, leftEdge, rightEdge;

        public override Rect GetRenderBounds() =>
            new Rect(0, 0, EffectiveSize.X, EffectiveSize.Y);

        public override void OnMessage(object message)
        {
            if (message is PlaybackClock anchor)
            {
                clock = anchor;
                if (!clock.Running || !requested) UpdateFrame();
                return;
            }
            if (message is not LineFrame && !ReferenceEquals(message, ClearFrame)) return;
            frame?.Dispose();
            frame = message as LineFrame;
            UpdateFrame(force: true);
        }

        public override void OnAnimationFrameUpdate()
        {
            requested = false;
            var now = CompositionNow;
            if (now >= nextFrame)
            {
                nextFrame = now - nextFrame > FrameInterval ? now + FrameInterval : nextFrame + FrameInterval;
                UpdateFrame();
            }
            else
            {
                RequestFrame();
            }
        }

        private void UpdateFrame(bool force = false)
        {
            if (frame is not { } line)
            {
                if (force) Invalidate();
                return;
            }

            double position = clock.Now;
            var progress = line.Duration > 0 ? Math.Clamp((position - line.Start) / line.Duration, 0, 1) : 0;
            var sample = SampleWords(line.Timings, position, line.TextWidth * progress,
                clock.ReduceMotion ? 0 : line.Amplitude);
            var swept = sample.Width;
            var x = GetHorizontalOffset(line.Ink, line.Viewport.Width, progress, swept);
            var right = Math.Clamp(x - line.Ink.X + swept, 0, line.Viewport.Width);
            if (force || Math.Abs(sample.Lift - lift) >= .04 || (sample.Lift == 0 && lift != 0) ||
                Math.Abs(x - offset) >= .25 || Math.Abs(right - sungRight) >= .25 ||
                (!clock.Running && (x != offset || right != sungRight || sample.Lift != lift)))
            {
                leftEdge = x - line.Ink.X + sample.Left;
                rightEdge = x - line.Ink.X + sample.Right;
                lift = sample.Lift;
                offset = x;
                sungRight = right;
                Invalidate();
            }
            RequestFrame();
        }

        private void RequestFrame()
        {
            if (requested || !clock.Running || frame is not { Duration: > 0 } line) return;
            if (clock.Now >= line.End) return;
            requested = true;
            RegisterForNextAnimationFrameUpdate();
        }

        public override void OnRender(ImmediateDrawingContext context)
        {
            if (frame is not { } line) return;
            if (line.Mask != null)
            {
                using (context.PushOpacityMask(line.Mask, line.Viewport.Translate(new Vector(DesktopLyricWindow.ShadowGutter, DesktopLyricWindow.ShadowGutter))))
                    Draw(context, line);
            }
            else
            {
                Draw(context, line);
            }
        }

        private void Draw(ImmediateDrawingContext context, LineFrame line)
        {
            const double gutter = DesktopLyricWindow.ShadowGutter;
            if (lift <= 0 || rightEdge <= 0 || leftEdge >= line.Viewport.Width)
            {
                DrawLayer(context, line, 0);
                return;
            }

            // Reuse the two line textures. Clip both fill and outline so no stationary copy
            // remains beneath the active word. Retain the outside gutter on the first/last word.
            double left = leftEdge <= 0 ? 0 : gutter + leftEdge;
            double right = rightEdge >= line.Viewport.Width ? EffectiveSize.X : gutter + rightEdge;
            if (left > 0)
                using (context.PushClip(new Rect(0, 0, left, EffectiveSize.Y)))
                    DrawLayer(context, line, 0);
            using (context.PushClip(new Rect(left, 0, right - left, EffectiveSize.Y)))
                DrawLayer(context, line, lift);
            if (right < EffectiveSize.X)
                using (context.PushClip(new Rect(right, 0, EffectiveSize.X - right, EffectiveSize.Y)))
                    DrawLayer(context, line, 0);
        }

        private void DrawLayer(ImmediateDrawingContext context, LineFrame line, double rise)
        {
            const double gutter = DesktopLyricWindow.ShadowGutter;
            var dest = new Rect(new Point(offset, -rise), line.Normal.Size);
            var source = new Rect(0, 0, line.Normal.PixelSize.Width, line.Normal.PixelSize.Height);
            context.DrawBitmap(line.Normal, source, dest);
            if (line.Sung == null || sungRight <= 0) return;
            using (context.PushClip(new Rect(gutter, gutter - rise, sungRight, line.Viewport.Height)))
                context.DrawBitmap(line.Sung, source, dest);
        }
    }
}
