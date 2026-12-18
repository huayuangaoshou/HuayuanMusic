using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace HuayuanPreview.R2;

public partial class SongRowView : UserControl
{
    // Column definitions belong to a single grid. Give each header and recycled row its own set.
    public static ColumnDefinitions TableColumns => new()
    {
        new(32, GridUnitType.Pixel), new(46, GridUnitType.Pixel),
        new(2.55, GridUnitType.Star) { MinWidth = 212 },
        new(1.35, GridUnitType.Star), new(1.45, GridUnitType.Star),
        new(68, GridUnitType.Pixel), new(56, GridUnitType.Pixel)
    };

    public SongRowView() => InitializeComponent();

    private void CommentInline(object? sender, RoutedEventArgs args)
    {
        if (DataContext is TrackRow row) this.FindAncestorOfType<R2ShellView>()?.OpenSongComments(row);
    }

    private async void ArtistInline(object? sender, RoutedEventArgs args)
    {
        if (DataContext is TrackRow row) await row.Owner.Host.ShowTrackCollectionAsync(row, artist: true);
    }

    private async void AlbumInline(object? sender, RoutedEventArgs args)
    {
        if (DataContext is TrackRow row) await row.Owner.Host.ShowTrackCollectionAsync(row, artist: false);
    }

    private void MoreInline(object? sender,RoutedEventArgs args)
    {
        if(sender is Button button && DataContext is TrackRow row && this.FindAncestorOfType<ListBox>() is { } list)
            InteractionController.Find(list)?.ShowRowMenu(row,button,false);
        args.Handled=true;
    }

    private void PlayInline(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not TrackRow row) return;
        var list = this.FindAncestorOfType<ListBox>();
        if (list != null && InteractionController.Find(list) is { } controller && Program.Desktop)
            controller.PlayRow(row);
        else
            row.PlayCommand.Execute(null);
    }
}
