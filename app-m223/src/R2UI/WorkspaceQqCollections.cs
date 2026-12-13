using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using HuayuanMusic.Provider.Qq;
using System.Text.Json;

namespace HuayuanPreview.R2;

public sealed partial class WorkspaceState
{
    private R2Page? qqArtistPage;
    private R2Page? qqAlbumPage;
    private string? qqArtistAlbumMid;
    private CancellationTokenSource? qqArtistAlbumRequest;

    private bool IsQqArtistAlbum(R2Page? page) => page is not null && (page == qqArtistPage || page == qqAlbumPage);

    private void InitializeQqArtistAlbums()
    {
        qqArtistPage = SongPage("歌手", []);
        qqAlbumPage = SongPage("专辑", []);
        Pages.Add(qqArtistPage);
        Pages.Add(qqAlbumPage);
        AddHeader(qqArtistPage, new StateViews());
        AddHeader(qqAlbumPage, new StateViews());
    }

    internal async Task OpenQqArtistAlbumAsync(string mid, bool artist, bool push = true)
    {
        var page = (artist ? qqArtistPage : qqAlbumPage)!;
        Save();
        if (push && (CurrentPage != page || qqArtistAlbumMid != mid))
        {
            back.Push(Here());
            forward.Clear();
        }
        qqArtistAlbumMid = mid;
        Navigate(page, false, saveCurrent: false);
        Fill(page, []);

        qqArtistAlbumRequest?.Cancel();
        using var request = new CancellationTokenSource(DesignTokens.ProviderUiTimeout);
        qqArtistAlbumRequest = request;
        var state = ((Grid)page.View).Children.OfType<StateViews>().Single(c => Grid.GetRow(c) == 0);
        state.Content = null;
        state.Loading();
        var provider = Host.Adapter.GetQq();
        bool Current() => ReferenceEquals(Host.Workspace, this) && CurrentPage == page && qqArtistAlbumMid == mid;
        try
        {
            var infoTask = artist ? provider.SingerAsync(mid, request.Token) : provider.AlbumAsync(mid, request.Token);
            var tracksTask = provider.CollectionTracksAsync(mid, artist, 0, request.Token);
            await Task.WhenAll(infoTask, tracksTask);
            if (!Current() || request.IsCancellationRequested) return;
            var info = await infoTask;
            heading.Text = info.Name;
            var header = new StackPanel
            {
                Spacing = DesignTokens.Space2, Margin = new Thickness(0, 0, 0, DesignTokens.Space3)
            };
            var identity = new StackPanel { Orientation = Orientation.Horizontal, Spacing = DesignTokens.Space3 };
            identity.Children.Add(QqArtwork(info.Cover, 98));
            if (info.Released.Length > 0)
                identity.Children.Add(new TextBlock { Text = "发行日期 · " + info.Released,
                    Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center });
            var surface = new Border { Classes = { "collection" }, Child = identity };
            TintCollection(surface, identity.Children[0]);
            header.Children.Add(surface);
            if (info.Description.Length > 0)
                header.Children.Add(new ScrollViewer { MaxHeight = 80, Content = new TextBlock
                    { Text = info.Description, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap } });

            if (artist) AddAlbums(header);
            header.Children.Add(new TextBlock { Text = artist ? "热门歌曲" : "专辑曲目", Classes = { "track-title" } });
            var tracks = await tracksTask;
            var rows = tracks.Tracks.Select(QqRow).ToList();
            Fill(page, rows);
            var moreTracks = AddMore(header, "更多歌曲", async token =>
            {
                tracks = await provider.CollectionTracksAsync(mid, artist, tracks.NextOffset, token);
                if (!Current()) return false;
                rows.AddRange(tracks.Tracks.Where(track => rows.All(row => row.QqSource?.Mid != track.Mid)).Select(QqRow));
                Fill(page, rows);
                return tracks.HasMore;
            });
            moreTracks.IsVisible = tracks.HasMore;
            state.Ready();
            state.IsVisible = true;
            state.Content = header;
            Program.Log("QQ_ARTIST_ALBUM", new { artist, tracks = rows.Count });

            void AddAlbums(StackPanel parent)
            {
                var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = DesignTokens.Space3 };
                parent.Children.Add(new TextBlock { Text = "专辑", Classes = { "track-title" } });
                parent.Children.Add(new ScrollViewer { Content = strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
                int offset = 0;
                var more = AddMore(parent, "更多专辑", AppendAlbumsAsync);
                more.IsVisible = false;
                _ = InitialAlbumsAsync();

                async Task InitialAlbumsAsync()
                {
                    using var pending = new CancellationTokenSource(DesignTokens.ProviderUiTimeout);
                    try { more.IsVisible = await AppendAlbumsAsync(pending.Token); }
                    catch (Exception error) when (IsQqCollectionError(error))
                    {
                        if (Current()) more.IsVisible = true;
                        Program.Log("QQ_ARTIST_ALBUM_LIST_FAILED", new { type = error.GetType().Name });
                    }
                }

                async Task<bool> AppendAlbumsAsync(CancellationToken token)
                {
                    var data = await provider.SingerAlbumsAsync(mid, offset, token);
                    if (!Current()) return false;
                    foreach (var album in data.Albums)
                        strip.Children.Add(new PlaylistCard
                        {
                            Margin = new Thickness(0, 4, 0, 4),
                            DataContext = new PlaylistCardModel(album.Name, "", QqArtwork(album.Cover, 172),
                                new AsyncRelayCommand(() => OpenQqArtistAlbumAsync(album.Mid, artist: false)))
                        });
                    offset = data.NextOffset;
                    return data.HasMore;
                }
            }
        }
        catch (Exception error) when (IsQqCollectionError(error))
        {
            if (Current() && ReferenceEquals(qqArtistAlbumRequest, request))
                state.Error(() => OpenQqArtistAlbumAsync(mid, artist, push: false));
            Program.Log("QQ_ARTIST_ALBUM_FAILED", new { artist, type = error.GetType().Name });
        }
        finally
        {
            if (ReferenceEquals(qqArtistAlbumRequest, request)) qqArtistAlbumRequest = null;
        }

        Button AddMore(StackPanel parent, string label, Func<CancellationToken, Task<bool>> load)
        {
            var button = new Button { Content = label, Classes = { "glass-pill" } };
            parent.Children.Add(button);
            button.Click += async (_, _) =>
            {
                if (!Current()) return;
                button.IsEnabled = false;
                using var pending = new CancellationTokenSource(DesignTokens.ProviderUiTimeout);
                try { button.IsVisible = await load(pending.Token); }
                catch (Exception error) when (IsQqCollectionError(error))
                { if (Current()) Host.Player.Notify("暂时无法加载更多，请重试"); }
                finally { button.IsEnabled = true; }
            };
            return button;
        }
    }

    private static bool IsQqCollectionError(Exception error) => error is IOException or InvalidDataException
        or HttpRequestException or JsonException or OperationCanceledException or UnauthorizedAccessException;
}
