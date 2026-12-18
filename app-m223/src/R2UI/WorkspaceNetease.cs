using HuayuanMusic.Provider.Contracts;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using HuayuanMusic.Provider.Netease;

namespace HuayuanPreview.R2;

public sealed partial class WorkspaceState
{
    private readonly Dictionary<long, NeteasePlaylist> neteasePublicLists = [];
    private readonly Dictionary<long, NeteasePlaylist> neteaseAccountLists = [];
    private readonly StateViews neteaseHomeState = new();
    private readonly StateViews neteaseRanksState = new();
    private readonly StackPanel neteaseAccountBody = new() { Spacing = DesignTokens.Space3 };
    private readonly ContentControl neteaseQr = new() { HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock neteaseAccountStatus = new() { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
    private R2Page? neteaseRanks;
    private R2Page? neteaseAccount;
    private StackPanel? neteasePlaylistSection;
    private CancellationTokenSource? neteaseCatalogRequest;
    private Button neteaseMore = null!;
    private Func<Task>? neteaseNextPage;
    private CancellationTokenSource? neteaseAccountRequest;
    private NeteaseProfile? neteaseProfile;
    private bool neteaseHomeLoaded;
    private bool neteaseRanksLoaded;
    private bool neteaseAccountLoaded;

    internal string NeteaseAccountLabel => neteaseProfile?.Nickname is { Length: > 0 } name ? name : "网易云账号";

    private (R2Page Home, R2Page Detail, R2Page Search, R2Page Queue, R2Page Gallery)
        InitializeNetease(StackPanel nav)
    {
        var homeBody = new StackPanel { Spacing = DesignTokens.Space4 };
        var homeHeader = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = DesignTokens.Space3 };
        homeHeader.Children.Add(new TextBlock { Text = "推荐歌单", Classes = { "track-title" }, VerticalAlignment = VerticalAlignment.Center });
        var rankingButton = NeteaseButton("排行榜", () => Navigate(neteaseRanks!));
        Grid.SetColumn(rankingButton, 1);
        homeHeader.Children.Add(rankingButton);
        homeBody.Children.Add(homeHeader);
        homeBody.Children.Add(neteaseHomeState);
        var home = new R2Page("首页", new ScrollViewer { Content = homeBody });
        neteaseRanks = new R2Page("排行榜", new ScrollViewer { Content = neteaseRanksState });
        var accountPanel = new StackPanel { Spacing = DesignTokens.Space3, Children = { neteaseAccountBody, neteaseAccountStatus, neteaseQr } };
        neteaseAccount = new R2Page("我的账号", new ScrollViewer { Content = accountPanel });
        AddNav(nav, home);
        AddNav(nav, neteaseRanks);
        AddNav(nav, neteaseAccount);
        neteasePlaylistSection = new StackPanel
        {
            Spacing = DesignTokens.Space1,
            IsVisible = false,
            Children =
            {
                new TextBlock { Text = "我的歌单", Classes = { "muted", "track-caption" }, Margin = new(8, 10, 0, 4) },
                playlistNav
            }
        };
        nav.Children.Add(neteasePlaylistSection);
        var detail = SongPage("歌单详情", []);
        neteaseMore = MoreRowsButton(detail, () => neteaseNextPage?.Invoke() ?? Task.CompletedTask);
        InteractionController.For(Lists[detail]).UseIncrementalItems = true;
        var searchPage = SongPage("搜索结果", []);
        Pages.Add(detail);
        Pages.Add(searchPage);
        InitializeNeteaseCollections();
        var queue = new R2Page("混合队列", new QueuePreview { DataContext = Host });
        Host.Adapter.NeteaseSessionExpired += ClearNeteaseAccount;
        return (home, detail, searchPage, queue, home);
    }

    private static Button NeteaseButton(string title, Action action)
    {
        var button = new Button { Content = title, Classes = { "glass-pill" }, HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += (_, _) => action();
        return button;
    }

    private void FocusNeteaseSearch() => Root.FindAncestorOfType<R2ShellView>()?.FocusSearch();

    internal void ActivateNetease()
    {
        EnterNeteasePage(CurrentPage);
        if (CurrentPage != neteaseAccount && !neteaseAccountLoaded && neteaseAccountRequest == null)
            _ = RefreshNeteaseAccountAsync();
    }

    private void EnterNeteasePage(R2Page page)
    {
        if (page == CatalogPage && !neteaseHomeLoaded) _ = LoadNeteaseCardsAsync(false);
        if (page == neteaseRanks && !neteaseRanksLoaded) _ = LoadNeteaseCardsAsync(true);
        if (page == neteaseAccount)
        {
            RenderNeteaseAccount();
            if (!neteaseAccountLoaded && neteaseAccountRequest == null) _ = RefreshNeteaseAccountAsync();
        }
    }

    private Task LoadNeteaseCardsAsync(bool ranks)
    {
        var state = ranks ? neteaseRanksState : neteaseHomeState;
        return RunNeteaseCatalogAsync(state, async (provider, ct) =>
        {
            var items = ranks ? await provider.RankingsAsync(ct) : await provider.RecommendationsAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (items.Length == 0)
            {
                state.Empty(ranks ? "暂无排行榜" : "暂无推荐歌单", "刷新", () => _ = LoadNeteaseCardsAsync(ranks));
                return;
            }
            var cards = new WrapPanel { ItemWidth = 188 };
            foreach (var item in items)
            {
                neteasePublicLists[item.Id] = item;
                cards.Children.Add(new PlaylistCard
                {
                    DataContext = new PlaylistCardModel(item.Name, "", NeteaseArtwork(item.Cover, 172),
                        new AsyncRelayCommand(() => OpenNeteaseListAsync(item.Id)))
                });
            }
            state.Ready();
            state.Content = cards;
            if (ranks) neteaseRanksLoaded = true;
            else neteaseHomeLoaded = true;
        });
    }

    internal Control NeteaseArtwork(string? source, double size) => source is null
        ? ArtworkPlaceholder.Create(size)
        : new TrackArtwork
        {
            DisplaySize = size,
            DataContext = new TrackRow(new CoreTrack(0, CorePlaybackAdapter.NeteasePrefix + "0", "", "", "", 0, source), this)
        };

    internal Control NeteaseAccountArtwork(double size) => NeteaseArtwork(neteaseProfile?.Avatar, size);

    internal void OpenNeteaseAccount() => Navigate(neteaseAccount!);

    private async Task OpenNeteaseListAsync(long id, bool push = true)
    {
        bool accountOnly = neteaseAccountLists.TryGetValue(id, out var accountList) && !neteasePublicLists.ContainsKey(id);
        var list = neteasePublicLists.GetValueOrDefault(id) ?? accountList;
        if (list is null) { Navigate(CatalogPage, false); return; }
        if (CurrentPage == DetailPage && SelectedPlaylistId != id)
        {
            Save();
            if (push) { back.Push(Here()); forward.Clear(); }
        }
        else Save();
        var prior = Here();
        var newPage = CurrentPage != DetailPage;
        if (push && newPage) { back.Push(prior); forward.Clear(); }
        SelectedPlaylistId = id;
        Navigate(DetailPage, false, saveCurrent: false);
        heading.Text = list.Name;
        Fill(DetailPage, []);
        var state = emptySongPages[DetailPage].Empty;
        var visible = new List<TrackRow>();
        PlaylistPager<NeteaseTrack>? pager = null;
        neteaseNextPage = LoadPage;
        await LoadPage();

        Task LoadPage()
        {
            if (CurrentPage != DetailPage || SelectedPlaylistId != id || neteaseNextPage != LoadPage)
                return Task.CompletedTask;
            if (pager is { IsCurrent: false })
                return OpenNeteaseListAsync(id, push: false);
            neteaseMore.IsVisible = false;
            var first = visible.Count == 0;
            return RunNeteaseCatalogAsync(state, async (provider, ct) =>
            {
                pager ??= provider.OpenPlaylist(id, accountOnly);
                if (!await pager.ReadNextAsync(tracks =>
                {
                    var rows = tracks.Select((t,i)=>FromPlaylistPosition(NeteaseRow(t),id,visible.Count+i)).ToArray();
                    Fill(DetailPage, visible.Concat(rows));
                    ContinueLoadedList(visible,rows);
                    visible.AddRange(rows);
                }, ct)) return;
                if (visible.Count == 0)
                {
                    if (pager.HasMore) state.Empty("本页暂无可用歌曲", "下一页", () => _ = LoadPage());
                    else state.Empty("暂无歌曲", "返回搜索", FocusNeteaseSearch);
                }
                else if (first)
                {
                    state.Ready();
                    Restore();
                }
                neteaseMore.Content = "加载更多";
                neteaseMore.IsVisible = pager.HasMore && visible.Count > 0;
                Program.Log("NETEASE_PLAYLIST_PAGE", new { count = visible.Count, more = pager.HasMore });
            }, LoadPage, onPartialError: first ? null : () =>
            {
                neteaseMore.Content = "加载失败，重试";
                neteaseMore.IsVisible = true;
            });
        }
    }

    internal async Task SearchNeteaseAsync(string value, bool push = true)
    {
        var query = value.Trim();
        if (query.Length == 0) return;
        Navigate(SearchPage, push);
        FilterText = query;
        heading.Text = "“" + query + "”的搜索结果";
        await LoadNeteaseSongsAsync(SearchPage, (provider, ct) => provider.SearchAsync(query, ct),
            () => SearchNeteaseAsync(query, push: false));
    }

    private Task LoadNeteaseSongsAsync(R2Page page, Func<NeteaseProvider, CancellationToken, Task<NeteaseTrack[]>> load,
        Func<Task> retry)
    {
        Fill(page, []);
        var state = emptySongPages[page].Empty;
        return RunNeteaseCatalogAsync(state, async (provider, ct) =>
        {
            var tracks = await load(provider, ct);
            ct.ThrowIfCancellationRequested();
            Fill(page, tracks.Select(NeteaseRow));
            if (tracks.Length == 0)
                state.Empty(page == SearchPage ? "没有找到相关歌曲" : "暂无歌曲", "返回搜索", FocusNeteaseSearch);
            else
            {
                state.Ready();
                Restore();
            }
        }, retry);
    }

    private TrackRow NeteaseRow(NeteaseTrack track) => new(new CoreTrack(0, CorePlaybackAdapter.NeteasePrefix +
        track.Id.ToString(CultureInfo.InvariantCulture), track.Title, track.Artist, track.Album, track.Seconds, track.Cover), this)
    {
        NeteaseArtistId = track.ArtistId,
        NeteaseAlbumId = track.AlbumId
    };

    private async Task RunNeteaseCatalogAsync(StateViews state, Func<NeteaseProvider, CancellationToken, Task> action,
        Func<Task>? retry = null, Action? onPartialError = null)
    {
        CancelNeteaseCatalog();
        using var request = new CancellationTokenSource();
        neteaseCatalogRequest = request;
        if (onPartialError is null) state.Loading();
        try { await action(Host.Adapter.GetNetease(), request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested)
            {
                if (onPartialError != null) onPartialError();
                else if (!state.IsVisible) Host.Player.Notify("部分歌曲未加载，可重新打开歌单重试");
                else state.Error(retry ?? (() => LoadNeteaseCardsAsync(CurrentPage == neteaseRanks)));
            }
            Program.Log("NETEASE_CATALOG_FAILED", new { type = error.GetType().Name });
        }
        finally
        {
            if (ReferenceEquals(neteaseCatalogRequest, request)) neteaseCatalogRequest = null;
        }
    }

    private void CancelNeteaseCatalog()
    {
        var request = neteaseCatalogRequest;
        neteaseCatalogRequest = null;
        request?.Cancel();
    }

    private void RestoreNeteasePage(R2Page page, long id, string query)
    {
        FilterText = query;
        if (page == DetailPage) { _ = OpenNeteaseListAsync(id, push: false); return; }
        if (page == SearchPage) { _ = SearchNeteaseAsync(query, push: false); return; }
        if (IsNeteaseCollectionPage(page)) { _ = OpenNeteaseCollectionAsync(id, page == neteaseArtistPage, push: false); return; }
        Navigate(page, false);
    }

    internal void PauseNetease()
    {
        if (neteaseCatalogRequest != null)
        {
            var page = CurrentPage;
            CancelNeteaseCatalog();
            // Restart an interrupted request only if the user returns to this page.
            neteaseResume = page;
        }
        CancelNeteaseAccount();
    }

    private R2Page? neteaseResume;

    internal void ResumeNetease()
    {
        if (neteaseResume == CurrentPage)
        {
            neteaseResume = null;
            if (CurrentPage == DetailPage || CurrentPage == SearchPage || IsNeteaseCollectionPage(CurrentPage))
            {
                RestoreNeteasePage(CurrentPage, SelectedPlaylistId, FilterText);
                if (!neteaseAccountLoaded && neteaseAccountRequest == null) _ = RefreshNeteaseAccountAsync();
                return;
            }
        }
        ActivateNetease();
    }

    internal void DisposeNetease()
    {
        Host.Adapter.NeteaseSessionExpired -= ClearNeteaseAccount;
        ResetNeteaseFavorites();
        PauseNetease();
    }

    private void CancelNeteaseAccount()
    {
        var request = neteaseAccountRequest;
        neteaseAccountRequest = null;
        request?.Cancel();
        neteaseQr.Content = null;
    }

    private Task RefreshNeteaseAccountAsync() => RunNeteaseAccountAsync(async (provider, ct) =>
    {
        if (!provider.HasSession)
        {
            ClearNeteaseAccount();
            return;
        }
        var profile = await provider.ProfileAsync(ct);
        ct.ThrowIfCancellationRequested();
        neteaseProfile = profile;
        RenderNeteaseAccount();
        Host.AccountChanged();
        var likes = RefreshNeteaseLikesAsync(provider, profile.Id, ct);
        try
        {
            var lists = await provider.PlaylistsAsync(ct);
            ct.ThrowIfCancellationRequested();
            SetNeteasePlaylists(lists);
        }
        finally { await likes; }
        ct.ThrowIfCancellationRequested();
        neteaseAccountLoaded = true;
    });

    private void RenderNeteaseAccount()
    {
        neteaseAccountBody.Children.Clear();
        if (neteaseProfile is { } profile)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = DesignTokens.Space3 };
            header.Children.Add(NeteaseAccountArtwork(48));
            header.Children.Add(new TextBlock { Text = profile.Nickname, Classes = { "track-title" }, VerticalAlignment = VerticalAlignment.Center });
            neteaseAccountBody.Children.Add(header);
            neteaseAccountBody.Children.Add(NeteaseButton("刷新云端红心", () =>
            {
                if (neteaseAccountRequest != null || neteaseLikesSync?.HasPending == true)
                {
                    Host.Player.Notify("正在同步，请稍后刷新");
                    return;
                }
                _ = RunNeteaseAccountAsync((provider,ct) =>
                    RefreshNeteaseLikesAsync(provider, profile.Id, ct, manual: true));
            }));
            neteaseAccountBody.Children.Add(NeteaseButton("退出登录", () =>
            {
                try
                {
                    CancelNeteaseAccount();
                    Host.Adapter.SignOutNetease();
                    ClearNeteaseAccount();
                    neteaseAccountStatus.Text = "已退出登录";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { neteaseAccountStatus.Text = "无法移除本机登录信息，请重试"; }
            }));
        }
        else
        {
            neteaseAccountBody.Children.Add(new TextBlock { Text = "游客模式", Classes = { "track-title" } });
            neteaseAccountBody.Children.Add(new TextBlock { Text = "搜索、排行榜和播放可直接使用。登录后可查看我的歌单。", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
            neteaseAccountBody.Children.Add(NeteaseButton("扫码登录", () => _ = SignInNeteaseAsync()));
        }
    }

    private void SetNeteasePlaylists(IEnumerable<NeteasePlaylist> lists)
    {
        foreach (var button in navPlaylists.Keys.ToArray()) navPlaylists.Remove(button);
        playlistNav.Children.Clear();
        neteaseAccountLists.Clear();
        foreach (var list in lists)
        {
            neteaseAccountLists[list.Id] = list;
            var artwork = NeteaseArtwork(list.Cover, 28);
            var label = new TextBlock { Text = list.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var layout = new Grid { ColumnDefinitions = new("28,*"), ColumnSpacing = DesignTokens.Space2 };
            layout.Children.Add(artwork);
            Grid.SetColumn(label, 1);
            layout.Children.Add(label);
            var button = new Button { Classes = { "nav" }, Content = layout, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Command = new AsyncRelayCommand(() => OpenNeteaseListAsync(list.Id)) };
            Avalonia.Automation.AutomationProperties.SetName(button, list.Name);
            CueFor(list.Id).Attach(layout,list.Name);
            navPlaylists.Add(button, list.Id);
            playlistNav.Children.Add(button);
        }
        neteasePlaylistSection!.IsVisible = neteaseAccountLists.Count > 0;
        if (CurrentPage != null) HighlightNavigation();
    }

    private void RefreshNeteaseQueueAccess()
    {
        foreach (var row in Host.Player.DisplayPlaybackQueue.Where(row => row.IsNeteaseTrack))
            row.RefreshAccess();
    }

    private void ClearNeteaseAccount()
    {
        RefreshNeteaseQueueAccess();
        var privateDetail = neteaseAccountLists.ContainsKey(SelectedPlaylistId) && !neteasePublicLists.ContainsKey(SelectedPlaylistId);
        neteaseProfile = null;
        ResetNeteaseFavorites();
        neteaseAccountLoaded = true;
        SetNeteasePlaylists([]);
        if (privateDetail)
        {
            neteaseNextPage = null;
            if (CurrentPage == DetailPage) Navigate(CatalogPage, false);
            Fill(DetailPage, []);
        }
        RenderNeteaseAccount();
        Host.AccountChanged();
    }

    private async Task SignInNeteaseAsync()
    {
        await RunNeteaseAccountAsync(async (provider, ct) =>
        {
            neteaseAccountStatus.Text = "正在获取二维码…";
            var key = await provider.CreateQrAsync(ct);
            ct.ThrowIfCancellationRequested();
            neteaseQr.Content = new NeteaseQr($"https://music.163.com/login?codekey={Uri.EscapeDataString(key)}");
            neteaseAccountStatus.Text = "请使用网易云音乐 App 扫码";
            for (var attempt = 0; attempt < 90; attempt++)
            {
                await Task.Delay(2000, ct);
                var result = await provider.PollQrAsync(key, ct);
                ct.ThrowIfCancellationRequested();
                if (result is { Code: 803, Session: { } session })
                {
                    Host.Adapter.StoreNeteaseSession(provider, session);
                    RefreshNeteaseQueueAccess();
                    ResetNeteaseFavorites();
                    neteaseAccountLoaded = false;
                    neteaseAccountStatus.Text = "已登录，正在读取歌单…";
                    return;
                }
                if (result.Code == 802) neteaseAccountStatus.Text = "已扫码，请在手机上确认";
                if (result.Code is 800 or 803) break;
            }
            neteaseAccountStatus.Text = "二维码已失效，请重新获取";
        });
        if (CurrentPage == neteaseAccount && ReferenceEquals(Host.Workspace, this) &&
            neteaseAccountRequest == null && !neteaseAccountLoaded && Host.Adapter.GetNetease().HasSession)
            await RefreshNeteaseAccountAsync();
    }

    private async Task RunNeteaseAccountAsync(Func<NeteaseProvider, CancellationToken, Task> action)
    {
        CancelNeteaseAccount();
        using var request = new CancellationTokenSource();
        neteaseAccountRequest = request;
        neteaseAccountStatus.Text = "";
        try { await action(Host.Adapter.GetNetease(), request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested)
                neteaseAccountStatus.Text = "网易云账号暂时不可用，仍可作为游客使用";
            Program.Log("NETEASE_ACCOUNT_FAILED", new { type = error.GetType().Name });
        }
        finally
        {
            if (ReferenceEquals(neteaseAccountRequest, request))
            {
                neteaseAccountRequest = null;
                neteaseQr.Content = null;
            }
        }
    }
}
