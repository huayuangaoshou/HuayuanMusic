using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.Input;
using HuayuanMusic.Provider.Netease;

namespace HuayuanPreview.R2;

public sealed partial class WorkspaceState
{
    private R2Page? neteaseArtistPage;
    private R2Page? neteaseAlbumPage;
    private readonly StateViews neteaseArtistAlbums = new();
    private readonly StackPanel neteaseAlbumHeader = new()
    {
        Orientation = Orientation.Horizontal, Spacing = DesignTokens.Space3, IsVisible = false
    };

    private bool IsNeteaseCollectionPage(R2Page page) =>
        IsNetease && (page == neteaseArtistPage || page == neteaseAlbumPage);

    private void InitializeNeteaseCollections()
    {
        neteaseArtistPage = SongPage("歌手", []);
        neteaseAlbumPage = SongPage("专辑", []);
        AddHeader(neteaseArtistPage, neteaseArtistAlbums);
        AddHeader(neteaseAlbumPage, neteaseAlbumHeader);
        Pages.Add(neteaseArtistPage);
        Pages.Add(neteaseAlbumPage);
    }

    private static void AddHeader(R2Page page, Control header)
    {
        var layout = (Grid)page.View;
        layout.RowDefinitions.Insert(0, new RowDefinition(GridLength.Auto));
        foreach (var child in layout.Children) Grid.SetRow(child, Grid.GetRow(child) + 1);
        if (header is StackPanel)
        {
            var surface = new Border { Classes = { "collection" }, Child = header };
            surface.Bind(Visual.IsVisibleProperty, header.GetObservable(Visual.IsVisibleProperty));
            layout.Children.Add(surface);
        }
        else layout.Children.Add(header);
    }

    internal Task OpenNeteaseCollectionAsync(long id, bool artist, bool push = true)
    {
        var page = (artist ? neteaseArtistPage : neteaseAlbumPage)!;
        Save();
        if (push && (CurrentPage != page || SelectedPlaylistId != id))
        {
            back.Push(Here());
            forward.Clear();
        }
        SelectedPlaylistId = id;
        Navigate(page, false, saveCurrent: false);
        if (artist)
        {
            neteaseArtistAlbums.Content = null;
            neteaseArtistAlbums.Loading();
        }
        else
        {
            neteaseAlbumHeader.IsVisible = false;
            neteaseAlbumHeader.Children.Clear();
        }

        return LoadNeteaseSongsAsync(page, async (provider, ct) =>
        {
            if (!artist)
            {
                var result = await provider.AlbumAsync(id, ct);
                ct.ThrowIfCancellationRequested();
                heading.Text = result.Album.Name;
                neteaseAlbumHeader.Children.Add(NeteaseArtwork(result.Album.Cover, 98));
                if (neteaseAlbumHeader.Parent is Border surface)
                    TintCollection(surface, neteaseAlbumHeader.Children[0]);
                if (result.Album.Published is { } date)
                    neteaseAlbumHeader.Children.Add(new TextBlock
                    {
                        Text = $"发行日期 · {date:yyyy-MM-dd}", Classes = { "muted" },
                        VerticalAlignment = VerticalAlignment.Center
                    });
                neteaseAlbumHeader.IsVisible = true;
                return result.Songs;
            }

            var resultArtist = await provider.ArtistAsync(id, ct);
            ct.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(resultArtist.Name)) heading.Text = resultArtist.Name;
            var songs = resultArtist.Songs;
            await LoadArtistAlbumsAsync(provider, id, ct);
            return songs;
        }, () => OpenNeteaseCollectionAsync(id, artist, push: false));
    }

    private async Task LoadArtistAlbumsAsync(NeteaseProvider provider, long id, CancellationToken ct)
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = DesignTokens.Space3 };
        var albums = new ScrollViewer
        {
            Content = strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var more = new Button { Content = "更多专辑", Classes = { "glass-pill" }, IsVisible = false };
        var header = new StackPanel
        {
            Spacing = DesignTokens.Space2, Margin = new Thickness(0, 0, 0, DesignTokens.Space3),
            Children =
            {
                new TextBlock { Text = "专辑", Classes = { "track-title" } },
                albums,
                more,
                new TextBlock { Text = "热门歌曲", Classes = { "track-title" } }
            }
        };
        int offset = 0;
        more.Click += async (_, _) =>
        {
            if (CurrentPage != neteaseArtistPage || SelectedPlaylistId != id) return;
            more.IsEnabled = false;
            using var request = new CancellationTokenSource(DesignTokens.ProviderUiTimeout);
            try { await AppendAsync(request.Token); }
            catch (Exception error) when (error is InvalidDataException or IOException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
            { Host.Player.Notify("暂时无法加载更多专辑，请重试"); }
            finally { more.IsEnabled = true; }
        };

        try
        {
            await AppendAsync(ct);
            if (ct.IsCancellationRequested || CurrentPage != neteaseArtistPage || SelectedPlaylistId != id) return;
            neteaseArtistAlbums.Ready();
            neteaseArtistAlbums.Content = header;
            if (strip.Children.Count == 0)
                strip.Children.Add(new TextBlock { Text = "暂无专辑", Classes = { "muted" } });
        }
        catch (Exception error) when (!ct.IsCancellationRequested &&
            error is InvalidDataException or IOException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            if (CurrentPage == neteaseArtistPage && SelectedPlaylistId == id)
                neteaseArtistAlbums.Error(async () =>
                {
                    using var retry = new CancellationTokenSource(DesignTokens.ProviderUiTimeout);
                    await LoadArtistAlbumsAsync(provider, id, retry.Token);
                });
        }

        async Task AppendAsync(CancellationToken token)
        {
            var data = await provider.ArtistAlbumsAsync(id, offset, token);
            token.ThrowIfCancellationRequested();
            if (CurrentPage != neteaseArtistPage || SelectedPlaylistId != id) return;
            foreach (var album in data.Albums)
                strip.Children.Add(new PlaylistCard
                {
                    Margin = new Thickness(0, 4, 0, 4),
                    DataContext = new PlaylistCardModel(album.Name, "", NeteaseArtwork(album.Cover, 172),
                        new AsyncRelayCommand(() => OpenNeteaseCollectionAsync(album.Id, artist: false)))
                });
            offset += 30;
            more.IsVisible = data.More;
        }
    }
}
