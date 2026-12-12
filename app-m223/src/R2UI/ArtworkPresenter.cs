using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace HuayuanPreview.R2;

internal static class ArtworkPlaceholder
{
    internal static readonly Geometry Note = Geometry.Parse("M9,3 L20,1 L20,15 C20,19 14,21 12,18 C10,15 13,13 17,13 L17,6 L12,7 L12,18 C12,22 6,24 4,21 C2,18 5,16 9,16 Z");
    private static readonly LinearGradientBrush Background = new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = new() { new(DesignTokens.AccentSoft, 0), new(DesignTokens.BlueMid, 1) }
    };

    internal static Control Create(double size, double? radius = null) => new Border
    {
        Width = size, Height = size, Background = Background,
        CornerRadius = new CornerRadius(radius ?? (size >= 100 ? 12 : 6)),
        Child = new PathIcon
        {
            Data = Note, Foreground = new SolidColorBrush(DesignTokens.RailHover),
            Width = size * .34, Height = size * .34,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        }
    };
}

public sealed class TrackArtwork : ContentControl
{
    public double DisplaySize { get; set; } = 38;
    public double? ArtworkRadius { get; set; }
    private int generation;
    private bool attached;
    private CancellationTokenSource? providerArtworkRequest;
    private Bitmap? providerArtworkBitmap;
    private CancellationTokenSource? visibleCoverRequest;
    private (TrackRow Row, string Account, string Id)? missingCover;
    private Rect? effectiveViewport;

    public TrackArtwork()
    {
        DataContextChanged += (_, _) => { if (attached) UpdateArtwork(); };
        AttachedToVisualTree += (_, _) => { attached = true; UpdateArtwork(); };
        DetachedFromVisualTree += (_, _) => { attached = false; generation++; Content = null; effectiveViewport = null; ClearProviderArtwork(); CancelVisibleCover(); };
        EffectiveViewportChanged += (_, args) =>
        {
            CancelVisibleCover();
            effectiveViewport = args.EffectiveViewport;
            QueueVisibleCover();
        };
    }

    private void UpdateArtwork()
    {
        int revision = ++generation;
        ClearProviderArtwork();
        CancelVisibleCover();
        missingCover = null;
        if (DataContext is not TrackRow row)
        {
            Content = ArtworkPlaceholder.Create(DisplaySize, ArtworkRadius);
            return;
        }
        if (row.IsKugouTrack)
        {
            var key = row.Track.Key;
            var account = key.Split(':', 3)[1];
            var url = row.Track.Cover ?? row.Owner.Host.Concept.CatalogArtwork(key[(key.LastIndexOf(':') + 1)..]);
            ShowKugouCover(row, account, url);
            if (url is null && DisplaySize < 100 && this.FindAncestorOfType<ListBoxItem>() is not null)
            {
                missingCover = (row, account, key[(key.LastIndexOf(':') + 1)..]);
                QueueVisibleCover();
            }
            return;
        }
        if (row.Track.Cover is null)
        {
            Content = new Border
            {
                Width = DisplaySize, Height = DisplaySize, ClipToBounds = true,
                CornerRadius = new CornerRadius(ArtworkRadius ?? 8),
                Child = new SkySleeve(row.Track.Title, row.Track.Artist)
            };
            return;
        }

        var image = new Image { Stretch = Stretch.UniformToFill, Opacity = 0 };
        image.Transitions = new() { new DoubleTransition { Property = OpacityProperty, Duration=DesignTokens.MotionEffectsFast.Duration,Easing=DesignTokens.MotionEffectsFast.Curve } };
        Content = new Border
        {
            Width = DisplaySize, Height = DisplaySize, CornerRadius = new CornerRadius(ArtworkRadius ?? 7), ClipToBounds = true,
            Child = new Grid { Children = { ArtworkPlaceholder.Create(DisplaySize, ArtworkRadius), image } }
        };
        if (row.IsNeteaseTrack || row.IsQqTrack) _ = ShowProviderArtworkAsync(row, image, revision);
        else _ = ShowLocalAsync(row, image, revision);
    }

    private void ShowKugouCover(TrackRow row, string account, string? url)
    {
        var cover = row.Owner.Host.Concept.Cover(account, url, DisplaySize);
        if (ArtworkRadius is { } radius && cover is Border border) border.CornerRadius = new CornerRadius(radius);
        Content = cover;
    }

    private void CancelVisibleCover()
    {
        visibleCoverRequest?.Cancel();
        visibleCoverRequest = null;
    }

    private void QueueVisibleCover()
    {
        if (!attached || missingCover is not { } target ||
            effectiveViewport?.Intersects(new Rect(Bounds.Size)) != true) return;
        _ = LoadVisibleCoverAsync(target.Row, target.Account, target.Id, generation);
    }

    private async Task LoadVisibleCoverAsync(TrackRow row, string account, string id, int revision)
    {
        using var request = new CancellationTokenSource();
        visibleCoverRequest = request;
        try
        {
            await Task.Delay(220, request.Token);
            var cover = await row.Owner.Host.Concept.FindVisibleTrackCoverAsync(account, id, row.Name, row.Singer, request.Token);
            if (request.IsCancellationRequested || revision != generation) return;
            missingCover = null;
            if (cover is not null) ShowKugouCover(row, account, cover);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(visibleCoverRequest, request)) visibleCoverRequest = null;
        }
    }

    private void ClearProviderArtwork()
    {
        providerArtworkRequest?.Cancel();
        providerArtworkRequest = null;
        providerArtworkBitmap?.Dispose();
        providerArtworkBitmap = null;
    }

    private async Task ShowProviderArtworkAsync(TrackRow row, Image image, int revision)
    {
        using var request = new CancellationTokenSource();
        providerArtworkRequest = request;
        try
        {
            var adapter = row.Owner.Host.Adapter;
            using var data = row.IsQqTrack
                ? await adapter.GetQq().OpenArtworkAsync(row.Track.Cover!, request.Token)
                : await adapter.GetNetease().OpenArtworkAsync(row.Track.Cover!, request.Token);
            var width = Math.Clamp((int)DisplaySize * 2, 32, 640);
            var bitmap = await Task.Run(() =>
            {
                using var codec = SkiaSharp.SKCodec.Create(data);
                if (codec is null || codec.Info.Width is <= 0 or > 4096 || codec.Info.Height is <= 0 or > 4096)
                    return null;
                data.Position = 0;
                return Bitmap.DecodeToWidth(data, width);
            }, request.Token);
            if (bitmap is null) return;
            if (revision != generation || request.IsCancellationRequested) { bitmap.Dispose(); return; }
            providerArtworkBitmap = bitmap;
            image.Source = bitmap;
            image.Opacity = 1;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or HttpRequestException or ObjectDisposedException) { }
        finally
        {
            if (ReferenceEquals(providerArtworkRequest, request)) providerArtworkRequest = null;
        }
    }

    private async Task ShowLocalAsync(TrackRow row, Image image, int revision)
    {
        try
        {
            Bitmap? bitmap = await row.Owner.Host.Concept.LoadLocalCover(row.Track.Cover!).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (revision != generation || bitmap == null)
                    return;
                image.Source = bitmap;
                image.Opacity = 1;
            });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            KugouArtwork.Diagnostic("LOCAL_ARTWORK_UNAVAILABLE");
        }
    }
}
