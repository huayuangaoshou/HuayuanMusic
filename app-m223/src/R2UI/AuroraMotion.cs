using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media.Transformation;
using Avalonia.Threading;

namespace HuayuanPreview.R2;

public partial class R2ShellView
{
    private int sleeveGeneration;
    private int navigationGeneration;
    private static TransformOperations Offset(double x, double y, double scale = 1) =>
        TransformOperations.Parse(FormattableString.Invariant($"translateX({x:F2}px) translateY({y:F2}px) scale({scale:F4})"));

    private static Transitions Spring() => new()
    {
        new TransformOperationsTransition
        {
            Property = RenderTransformProperty,
            Duration = DesignTokens.MotionSpatialFastDuration,
            Easing = DesignTokens.MotionSpatialDefaultEasing
        }
    };

    private void InitializeAurora()
    {
        DockOptics.IsVisible = !DesignTokens.ShaderDegrade;
        SourceButtons.SizeChanged += (_, _) => PositionMarker(false);
        DetachedFromVisualTree += (_, _) =>
        {
            navigationGeneration++;
            sleeveGeneration++;
            LyricSleeve.LayoutUpdated -= BeginSleeveFlight;
        };
    }

    // Use the laid-out button position: disabled platforms take up no space.
    private void PositionMarker(bool animate)
    {
        var selected = SourceButtons.Children.FirstOrDefault(c => c.IsVisible && c.Classes.Contains("selected"));
        SourceMarker.IsVisible = selected != null;
        if (selected == null) return;
        if (!animate || !PageMotion) SourceMarker.Transitions = null;
        else SourceMarker.Transitions ??= Spring();
        SourceMarker.RenderTransform = Offset(0, selected.Bounds.Y);
    }

    private void AnimateWorkspace()
    {
        var generation = ++navigationGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != navigationGeneration) return;
            PositionMarker(true);
            if (!PageMotion) return;
            WorkspaceSurface.Transitions = null;
            WorkspaceSurface.RenderTransform = Offset(0, motionLevel == 1 ? 5 : 10);
            WorkspaceSurface.Opacity = motionLevel == 1 ? .86 : .72;
            WorkspaceSurface.Transitions = new Transitions
            {
                new TransformOperationsTransition { Property = RenderTransformProperty,
                    Duration = DesignTokens.MotionSpatialFastDuration, Easing = DesignTokens.MotionSpatialDefaultEasing },
                new DoubleTransition { Property = OpacityProperty,
                    Duration = DesignTokens.MotionEffectsFastDuration, Easing = DesignTokens.EmphasizedDecelerate }
            };
            WorkspaceSurface.RenderTransform = Offset(0, 0);
            WorkspaceSurface.Opacity = 1;
        }, DispatcherPriority.Loaded);
    }

    // Map the two cover centres in the same coordinate system, independent of DPI.
    private TransformOperations FoldedSleeve()
    {
        var dock = DockSleeve.TranslatePoint(new Point(DockSleeve.Bounds.Width / 2, DockSleeve.Bounds.Height / 2), Root);
        var parent = LyricSleeve.Parent as Control;
        var full = parent?.TranslatePoint(LyricSleeve.Bounds.Center, Root);
        if (dock is not { } start || full is not { } end || DockSleeve.Bounds.Width <= 0 || LyricSleeve.Bounds.Width <= 0)
            return Offset(0, 0);
        return Offset(start.X - end.X, start.Y - end.Y, DockSleeve.Bounds.Width / LyricSleeve.Bounds.Width);
    }

    private void BeginSleeveFlight(object? sender, EventArgs e)
    {
        LyricSleeve.LayoutUpdated -= BeginSleeveFlight;
        if (!lyricOpen || reduceMotion) return;
        LyricControls.Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Delay = TimeSpan.FromMilliseconds(145),
                Duration = DesignTokens.MotionEffectsFastDuration, Easing = DesignTokens.EmphasizedDecelerate }
        };
        LyricControls.Opacity = 1;
        LyricSleeve.Transitions = null;
        LyricSleeve.RenderTransform = FoldedSleeve();
        LyricSleeve.Transitions = Spring();
        LyricSleeve.RenderTransform = Offset(0, 0);
    }
}
