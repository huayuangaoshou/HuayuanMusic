using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace HuayuanPreview.R2;

public sealed partial class WorkspaceState
{
    // Observe only the header's existing artwork. Never create a second provider tile.
    private static void TintCollection(Border card, Control cover)
    {
        Image? image = null;
        int revision = 0;
        void Disconnect()
        {
            ++revision;
            if (image != null) image.PropertyChanged -= ImageChanged;
            image = null;
        }
        void Observe()
        {
            Disconnect();
            var tile = cover is TrackArtwork track ? track.Content as Border : cover as Border;
            if (tile?.Child is Grid layers)
                image = layers.Children.OfType<Image>().FirstOrDefault();
            if (image != null) image.PropertyChanged += ImageChanged;
            Refresh();
        }
        void ImageChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == Image.SourceProperty) Refresh();
        }
        async void Refresh()
        {
            var id = ++revision;
            card.ClearValue(Border.BackgroundProperty);
            if (!DesktopPreferences.Behavior.CoverColor || image?.Source is not Bitmap source) return;
            try
            {
                using var sample = CoverColorExtractor.Snapshot(source);
                var color = await CoverColorExtractor.ExtractAsync(sample);
                if (revision != id || color is not { } c || !cover.IsAttachedToVisualTree()) return;
                card.Background = new LinearGradientBrush
                {
                    StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
                    GradientStops = new()
                    {
                        new(Color.FromArgb(53,c.R,c.G,c.B),0),
                        new(Color.FromArgb(28,255,181,216),.55),
                        new(Color.FromArgb(36,169,215,255),1)
                    }
                };
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                KugouArtwork.Diagnostic("HEADER_COLOR_UNAVAILABLE");
            }
        }
        cover.AttachedToVisualTree += (_,_) => Observe();
        cover.DetachedFromVisualTree += (_,_) => Disconnect();
        cover.PropertyChanged += (_,e) =>
        {
            if (e.Property == ContentControl.ContentProperty && cover.IsAttachedToVisualTree()) Observe();
        };
        if (cover.IsAttachedToVisualTree()) Observe();
    }
}
