using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace HuayuanPreview.R2;

public partial class R2ShellView
{
    private Image? albumImage;
    private Color? albumColor;
    private bool matchCover;
    private int lightRevision;

    private void InitializeAlbumLight()
    {
        DockArt.PropertyChanged += (_, e) =>
        {
            if (e.Property != ContentControl.ContentProperty) return;
            ObserveArtwork();
            RevealSleeve(DockArt);
        };
        StageArt.DataContextChanged += (_, _) =>
        {
            if (lyricOpen) RevealSleeve(StageArt);
        };
        ActualThemeVariantChanged += (_, _) => PaintAlbumLight();
        AttachedToVisualTree += (_, _) => ObserveArtwork();
        DetachedFromVisualTree += (_, _) => StopObservingArtwork();
    }

    private void StopObservingArtwork()
    {
        ++lightRevision;
        if (albumImage != null) albumImage.PropertyChanged -= ImageChanged;
        albumImage = null;
    }

    private void ObserveArtwork()
    {
        StopObservingArtwork();
        // Observe the existing dock image, including provider tiles. No extra cover request.
        if (DockArt.Content is Border { Child: Grid layers })
            albumImage = layers.Children.OfType<Image>().FirstOrDefault();
        if (albumImage != null) albumImage.PropertyChanged += ImageChanged;
        SampleAlbumLight();
    }

    private void ImageChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Image.SourceProperty) SampleAlbumLight();
    }

    private async void SampleAlbumLight()
    {
        var revision = ++lightRevision;
        Color? next = null;
        if (matchCover && albumImage?.Source is Bitmap source)
        {
            try
            {
                // Provider images can be disposed on track switch. Only the private thumbnail
                // crosses the await. Never dispose or retain the cache-owned source.
                using var sample = CoverColorExtractor.Snapshot(source);
                next = await CoverColorExtractor.ExtractAsync(sample);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                KugouArtwork.Diagnostic("ALBUM_LIGHT_UNAVAILABLE");
            }
        }
        if (revision != lightRevision) return;
        albumColor = next;
        PaintAlbumLight();
    }

    private void PaintAlbumLight()
    {
        if (albumColor is not { } color)
        {
            CoverTint.Background = Root.Background;
            AlbumGlow.Background = Brushes.Transparent;
            return;
        }
        var dark = ActualThemeVariant == ThemeVariant.Dark;
        CoverTint.Background = new SolidColorBrush(CoverColorExtractor.TintForBackground(color, dark));
        // Keep saturated artwork subordinate to the two permanent pink and blue lights.
        AlbumGlow.Background = new SolidColorBrush(Color.FromArgb(dark ? (byte)138 : (byte)112,
            color.R, color.G, color.B));
    }

    private void RevealSleeve(Control art)
    {
        if (reduceMotion || !art.IsEffectivelyVisible || !art.IsAttachedToVisualTree()) return;
        art.Transitions = null;
        art.RenderTransform = Offset(0, 0, .965);
        art.Opacity = .68;
        art.Transitions = new Transitions
        {
            new TransformOperationsTransition { Property = RenderTransformProperty,
                Duration = DesignTokens.MotionEffectsSlowDuration, Easing = DesignTokens.EmphasizedDecelerate },
            new DoubleTransition { Property = OpacityProperty,
                Duration = DesignTokens.MotionEffectsDefault.Duration, Easing = DesignTokens.EmphasizedDecelerate }
        };
        art.RenderTransform = Offset(0, 0);
        art.Opacity = 1;
    }

    private void SyncDrift()
    {
        SetAmbientMotion(lyricOpen && !commentsOpen && model?.Player.State.Playing == true &&
            Window is { IsVisible: true, WindowState: not WindowState.Minimized });
    }

    private void SetAmbientMotion(bool playing)
    {
        var moving = playing && !reduceMotion && PageMotion;
        var breathe = moving && stage != Stage.Text;
        if (BreathFrame.Classes.Contains("breathe") != (breathe && motionLevel == 2))
            BreathFrame.Classes.Set("breathe", breathe && motionLevel == 2);
        if (BreathFrame.Classes.Contains("breathe-soft") != (breathe && motionLevel == 1))
            BreathFrame.Classes.Set("breathe-soft", breathe && motionLevel == 1);
        if (Dawn.Classes.Contains("drift-pink") == moving) return;
        Dawn.Classes.Set("drift-pink", moving);
        Dusk.Classes.Set("drift-blue", moving);
    }
}
