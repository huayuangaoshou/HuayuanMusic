using HuayuanMusic.Provider.Contracts;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.Input;
using HuayuanMusic.Provider.Qq;

namespace HuayuanPreview.R2;

public sealed partial class WorkspaceState
{
    private readonly StateViews qqRecommendations = new();
    private readonly StateViews qqHomeRanks = new();
    private readonly StateViews qqRankings = new();
    private readonly Dictionary<StateViews, CancellationTokenSource> qqCatalogRequests = [];
    private readonly Dictionary<long, QqCatalogCard> qqPlaylistCards = [];
    private readonly Dictionary<long, QqCatalogCard> qqRankingCards = [];
    private readonly List<TrackRow> qqPlaylistRows = [];
    private readonly HashSet<string> qqPlaylistMids = new(StringComparer.Ordinal);
    private R2Page? qqRanksPage, qqRankDetail;
    private QqRankingGroup[]? qqGroups;
    private Button qqPlaylistMore = null!;
    private long qqOpenPlaylist, qqLoadedRank;
    private PlaylistPager<QqTrack>? qqPager;
    private bool qqRecommendationsLoaded, qqHomeRanksLoaded, qqRankingsLoaded;

    private (R2Page Home, R2Page Playlist) InitializeQqCatalog(StackPanel nav)
    {
        var homeBody = new StackPanel { Spacing = DesignTokens.Space4 };
        var search = NeteaseButton("搜索 QQ 音乐", FocusQqSearch);
        homeBody.Children.Add(search);
        homeBody.Children.Add(new TextBlock { Text = "推荐歌单", Classes = { "track-title" } });
        homeBody.Children.Add(qqRecommendations);
        var rankHeader = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = DesignTokens.Space3 };
        rankHeader.Children.Add(new TextBlock { Text = "排行榜", Classes = { "track-title" },
            VerticalAlignment = VerticalAlignment.Center });
        var allRanks = NeteaseButton("查看全部", () => Navigate(qqRanksPage!));
        Grid.SetColumn(allRanks, 1);
        rankHeader.Children.Add(allRanks);
        homeBody.Children.Add(rankHeader);
        homeBody.Children.Add(qqHomeRanks);

        var home = new R2Page("首页", new ScrollViewer { Content = homeBody });
        qqRanksPage = new R2Page("排行榜", new ScrollViewer { Content = qqRankings });
        AddNav(nav, home);
        AddNav(nav, qqRanksPage);

        var playlist = SongPage("歌单详情", []);
        InteractionController.For(Lists[playlist]).UseIncrementalItems = true;
        qqPlaylistMore = MoreRowsButton(playlist, LoadQqPlaylistPageAsync);
        qqRankDetail = SongPage("榜单详情", []);
        Pages.Add(playlist);
        Pages.Add(qqRankDetail);
        return (home, playlist);
    }

    private static Button MoreRowsButton(R2Page page, Func<Task> load)
    {
        var grid = (Grid)page.View;
        var button = new Button
        {
            Content = "加载更多", Classes = { "glass-pill" }, IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, DesignTokens.Space2, 0, 0)
        };
        Grid.SetRow(button, grid.RowDefinitions.Count);
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        grid.Children.Add(button);
        button.Click += (_, _) => _ = load();
        return button;
    }

    private void EnterQqPage(R2Page page)
    {
        if (page == CatalogPage)
        {
            if (!qqRecommendationsLoaded) _ = LoadQqRecommendationsAsync();
            if (!qqHomeRanksLoaded) _ = LoadQqRanksAsync(preview: true);
        }
        if (page == qqRanksPage && !qqRankingsLoaded) _ = LoadQqRanksAsync(preview: false);
        if (page == qqAccountPage) EnterQqAccountPage();
        if (page == SearchPage && qqQuery.Length > 0) heading.Text = "“" + qqQuery + "”的搜索结果";
    }

    private Task LoadQqRecommendationsAsync() => RunQqCatalogAsync(qqRecommendations, "recommendations", async (provider, ct) =>
    {
        var cards = await provider.RecommendationsAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (cards.Length == 0)
        {
            qqRecommendations.Empty("暂无推荐歌单", "刷新", () => _ = LoadQqRecommendationsAsync());
            return;
        }
        foreach (var card in cards) qqPlaylistCards[card.Id] = card;
        qqRecommendations.Ready();
        qqRecommendations.Content = QqCards(cards, ranking: false);
        qqRecommendationsLoaded = true;
        Program.Log("QQ_RECOMMENDATIONS", new { count = cards.Length });
    }, LoadQqRecommendationsAsync);

    private Task LoadQqRanksAsync(bool preview)
    {
        var state = preview ? qqHomeRanks : qqRankings;
        return RunQqCatalogAsync(state, "rankings", async (provider, ct) =>
        {
            var groups = qqGroups ?? await provider.RankingsAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (groups.Length == 0)
            {
                state.Empty("暂无排行榜", "刷新", () => _ = LoadQqRanksAsync(preview));
                return;
            }
            qqGroups = groups;
            foreach (var card in groups.SelectMany(group => group.Cards)) qqRankingCards[card.Id] = card;
            state.Ready();
            if (preview)
            {
                state.Content = QqCards(groups[0].Cards.Take(4), ranking: true);
                qqHomeRanksLoaded = true;
            }
            else
            {
                var section = new StackPanel { Spacing = DesignTokens.Space3 };
                foreach (var group in groups)
                {
                    section.Children.Add(new TextBlock { Text = group.Title, Classes = { "track-title" } });
                    section.Children.Add(QqCards(group.Cards, ranking: true));
                }
                state.Content = section;
                qqRankingsLoaded = true;
            }
            Program.Log("QQ_RANKINGS", new { groups = groups.Length, count = qqRankingCards.Count, preview });
        }, () => LoadQqRanksAsync(preview));
    }

    private WrapPanel QqCards(IEnumerable<QqCatalogCard> cards, bool ranking)
    {
        var panel = new WrapPanel { ItemWidth = 188 };
        foreach (var card in cards)
        {
            var cover = card.Cover is null ? ArtworkPlaceholder.Create(172)
                : new TrackArtwork { DisplaySize = 172, DataContext = new TrackRow(
                    new CoreTrack(0, CorePlaybackAdapter.QqPrefix, "", "", "", 0, card.Cover), this) };
            panel.Children.Add(new PlaylistCard
            {
                DataContext = new PlaylistCardModel(card.Title, card.Subtitle, cover,
                    new AsyncRelayCommand(() => OpenQqCollectionAsync(card.Id, ranking)))
            });
        }
        return panel;
    }

    private Task OpenQqCollectionAsync(long id, bool ranking, bool push = true)
    {
        var card = (ranking ? qqRankingCards : qqPlaylistCards).GetValueOrDefault(id);
        if (card is null) return Task.CompletedTask;
        var page = ranking ? qqRankDetail! : DetailPage;
        if (CurrentPage != page || SelectedPlaylistId != id)
        {
            Save();
            if (push) { back.Push(Here()); forward.Clear(); }
            PauseQq();
            SelectedPlaylistId = id;
            Navigate(page, false, saveCurrent: false);
        }
        heading.Text = card.Title;
        if (ranking) return qqLoadedRank == id ? Task.CompletedTask : LoadQqRankTracksAsync(id);
        if (qqOpenPlaylist != id || qqPager is { IsCurrent: false })
        {
            qqOpenPlaylist = id;
            qqPlaylistRows.Clear();
            qqPlaylistMids.Clear();
            qqPager = null;
            qqPlaylistMore.IsVisible = false;
            Fill(page, []);
        }
        else if (qqPager is { Offset: > 0 })
        {
            qqPlaylistMore.IsVisible = qqPager.HasMore && qqPlaylistRows.Count > 0;
            Restore();
            return Task.CompletedTask;
        }
        return LoadQqPlaylistPageAsync();
    }

    private Task LoadQqRankTracksAsync(long id)
    {
        var page = qqRankDetail!;
        var state = emptySongPages[page].Empty;
        qqLoadedRank = 0;
        Fill(page, []);
        return RunQqCatalogAsync(state, "ranking-tracks", async (provider, ct) =>
        {
            var tracks = await provider.RankingTracksAsync(id, ct);
            ct.ThrowIfCancellationRequested();
            Fill(page, tracks.Select(QqRow));
            if (tracks.Length > 0) qqLoadedRank = id;
            QqTracksReady(state, tracks.Length, () => LoadQqRankTracksAsync(id));
            Program.Log("QQ_RANK_TRACKS", new { id, count = tracks.Length });
        }, () => LoadQqRankTracksAsync(id));
    }

    private Task LoadQqPlaylistPageAsync()
    {
        var state = emptySongPages[DetailPage].Empty;
        var id = qqOpenPlaylist;
        if (CurrentPage != DetailPage || SelectedPlaylistId != id) return Task.CompletedTask;
        if (qqPager is { IsCurrent: false } or { HasMore: false })
            return Reload();
        Task Reload()
        {
            qqOpenPlaylist = 0;
            return OpenQqCollectionAsync(id, false, push: false);
        }

        qqPlaylistMore.IsVisible = false;
        return RunQqCatalogAsync(state, "playlist-tracks", async (provider, ct) =>
        {
            var pager = qqPager ??= provider.OpenPlaylist(id);
            var first = qqPlaylistRows.Count == 0;
            if (!await pager.ReadNextAsync(tracks =>
            {
                var next = tracks.DistinctBy(t => t.Mid).Where(t => !qqPlaylistMids.Contains(t.Mid)).ToArray();
                var rows = next.Select((t,i)=>FromPlaylistPosition(QqRow(t),id,qqPlaylistRows.Count+i)).ToArray();
                Fill(DetailPage, qqPlaylistRows.Concat(rows));
                qqPlaylistMids.UnionWith(next.Select(t => t.Mid));
                ContinueLoadedList(qqPlaylistRows,rows);
                qqPlaylistRows.AddRange(rows);
            }, ct)) return;
            if (first && qqPlaylistRows.Count == 0 && pager.HasMore)
                state.Empty("本页暂无可用歌曲", "下一页", () => _ = LoadQqPlaylistPageAsync());
            else if (first) QqTracksReady(state, qqPlaylistRows.Count, Reload);
            qqPlaylistMore.Content = "加载更多";
            qqPlaylistMore.IsVisible = pager.HasMore && qqPlaylistRows.Count > 0;
            Program.Log("QQ_PLAYLIST_TRACKS", new { total = qqPlaylistRows.Count, more = pager.HasMore });
        }, LoadQqPlaylistPageAsync, onPartialError: qqPlaylistRows.Count == 0 ? null : () =>
        {
            qqPlaylistMore.Content = "加载失败，重试";
            qqPlaylistMore.IsVisible = true;
        });
    }

    private void QqTracksReady(StateViews state, int count, Func<Task> retry)
    {
        if (count == 0)
        {
            state.Empty("暂无歌曲", "刷新", () => _ = retry());
            return;
        }
        state.Ready();
        Restore();
    }

    private async Task RunQqCatalogAsync(StateViews state, string section, Func<QqProvider, CancellationToken, Task> load,
        Func<Task> retry, Action? onPartialError = null)
    {
        if (qqCatalogRequests.ContainsKey(state)) return;
        using var request = new CancellationTokenSource();
        qqCatalogRequests.Add(state, request);
        if (onPartialError is null) state.Loading();
        try { await load(Host.Adapter.GetQq(), request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (request.IsCancellationRequested) return;
            if (onPartialError is null) state.Error(retry);
            else onPartialError();
            Program.Log("QQ_CATALOG_FAILED", new { section, type = error.GetType().Name });
        }
        finally
        {
            if (qqCatalogRequests.GetValueOrDefault(state) == request) qqCatalogRequests.Remove(state);
        }
    }

    private void PauseQq()
    {
        CancelQqSearch();
        CancelQqAccount();
        qqArtistAlbumRequest?.Cancel();
        var requests = qqCatalogRequests.Values.ToArray();
        qqCatalogRequests.Clear();
        foreach (var request in requests) request.Cancel();
    }

    internal void ResumeQq()
    {
        var provider = Host.Adapter.GetQq();
        _ = RefreshQqVipAsync(provider, CancellationToken.None);
        if (provider.HasSession && qqFavoriteLibrary is null) _ = RefreshQqLikesAsync(provider);
        if (IsQqDetail(CurrentPage))
            _ = OpenQqCollectionAsync(SelectedPlaylistId, CurrentPage == qqRankDetail, push: false);
        else if (IsQqArtistAlbum(CurrentPage) && qqArtistAlbumMid is { } mid)
            _ = OpenQqArtistAlbumAsync(mid, CurrentPage == qqArtistPage, push: false);
        else
            EnterQqPage(CurrentPage);
    }

    private bool IsQqDetail(R2Page page) => page == DetailPage || page == qqRankDetail;

    private void RestoreQqPoint(BrowsePoint point)
    {
        FilterText = point.Filter;
        if (IsQqDetail(point.Page))
        {
            _ = OpenQqCollectionAsync(point.Playlist, point.Page == qqRankDetail, push: false);
            return;
        }
        if (IsQqArtistAlbum(point.Page) && point.QqCollectionMid is { } mid)
        {
            _ = OpenQqArtistAlbumAsync(mid, point.Page == qqArtistPage, push: false);
            return;
        }
        Navigate(point.Page, false);
        if (point.Page == SearchPage && point.Filter.Length > 0 && point.Filter != qqQuery)
            _ = SearchQqAsync(point.Filter, push: false);
    }
}
