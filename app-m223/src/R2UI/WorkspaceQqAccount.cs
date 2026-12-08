using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using HuayuanMusic.Provider.Qq;

namespace HuayuanPreview.R2;

public sealed partial class WorkspaceState
{
    private readonly StackPanel qqAccountBody = new() { Spacing = DesignTokens.Space3 };
    private readonly ContentControl qqLoginHost = new() { HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock qqAccountStatus = new() { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel qqOwnNav = new() { Spacing = 2 };
    private readonly StackPanel qqFavoriteNav = new() { Spacing = 2 };
    private readonly Dictionary<long, QqAccountPlaylist> qqAccountLists = [];
    private R2Page? qqAccountPage;
    private StackPanel? qqPlaylistSection;
    private CancellationTokenSource? qqAccountRequest;
    private QqProfile? qqProfile;
    private bool qqAccountLoaded;
    private CancellationTokenSource? qqLikesRequest;
    private HashSet<string> qqLikedMids = new(StringComparer.Ordinal);

    internal bool IsQqLiked(string? mid) => mid is not null && qqLikedMids.Contains(mid);

    private void SetQqLikes(HashSet<string> mids)
    {
        qqLikedMids = mids;
        foreach (var list in Lists.Values)
            foreach (var row in list.Items.OfType<TrackRow>()) row.RefreshFavorite();
        foreach (var row in Host.Player.DisplayPlaybackQueue.Where(row => row.IsQqTrack)) row.RefreshFavorite();
        if (Host.Player.DisplayedPlayingSong is { IsQqTrack: true } current) current.RefreshFavorite();
    }

    internal string QqAccountLabel => qqProfile?.Name is { Length: > 0 } name ? name : "登录 QQ 音乐";

    private void InitializeQqAccount(StackPanel nav)
    {
        var body = new StackPanel
        {
            Spacing = DesignTokens.Space3,
            Children = { qqAccountBody, qqAccountStatus, qqLoginHost }
        };
        qqAccountPage = new R2Page("我的账号", new ScrollViewer { Content = body });
        AddNav(nav, qqAccountPage);

        qqPlaylistSection = new StackPanel
        {
            Spacing = DesignTokens.Space1,
            IsVisible = false,
            Children =
            {
                new TextBlock { Text = "我的歌单", Classes = { "muted", "track-caption" }, Margin = new(8, 10, 0, 4) },
                qqOwnNav,
                new TextBlock { Text = "收藏歌单", Classes = { "muted", "track-caption" }, Margin = new(8, 10, 0, 4) },
                qqFavoriteNav
            }
        };
        nav.Children.Add(qqPlaylistSection);
        Host.Adapter.QqSessionExpired += ClearQqAccount;
    }

    internal Control QqArtwork(string? source, double size) => source is null
        ? ArtworkPlaceholder.Create(size)
        : new TrackArtwork
        {
            DisplaySize = size,
            DataContext = new TrackRow(new CoreTrack(0, CorePlaybackAdapter.QqPrefix, "", "", "", 0, source), this)
        };

    internal Control QqAccountArtwork(double size) => QqArtwork(qqProfile?.Avatar, size);

    internal void OpenQqAccount()
    {
        if (qqAccountPage is null) return;
        Navigate(qqAccountPage);
        RenderQqAccount();
        if (!qqAccountLoaded && qqAccountRequest == null) _ = RefreshQqAccountAsync();
    }

    private void EnterQqAccountPage()
    {
        RenderQqAccount();
        if (qqAccountRequest == null) _ = RefreshQqAccountAsync();
    }

    private void RenderQqAccount()
    {
        qqAccountBody.Children.Clear();
        if (qqProfile is { } profile)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = DesignTokens.Space3 };
            header.Children.Add(QqAccountArtwork(48));
            header.Children.Add(new TextBlock
            {
                Text = profile.Name, Classes = { "track-title" }, VerticalAlignment = VerticalAlignment.Center
            });
            qqAccountBody.Children.Add(header);
            qqAccountBody.Children.Add(GhostButton("退出登录", () =>
            {
                try
                {
                    Host.Adapter.SignOutQq();
                    ClearQqAccount();
                    qqAccountStatus.Text = "已退出登录";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { qqAccountStatus.Text = "无法移除本机登录信息，请重试"; }
            }));
        }
        else
        {
            qqAccountBody.Children.Add(new TextBlock { Text = "游客模式", Classes = { "track-title" } });
            qqAccountBody.Children.Add(new TextBlock
            {
                Text = "搜索、推荐歌单、排行榜和免费曲可直接播放。登录后可查看我的歌单与收藏歌单。",
                Classes = { "muted" }, TextWrapping = TextWrapping.Wrap
            });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = DesignTokens.Space2 };
            actions.Children.Add(GhostButton("登录 QQ 音乐", OpenQqWebLogin));
            actions.Children.Add(GhostButton("粘贴 Cookie 登录", ShowQqCookieImport));
            qqAccountBody.Children.Add(actions);
        }
    }

    private static Button GhostButton(string title, Action action)
    {
        var button = new Button { Content = title, Classes = { "glass-pill" }, HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += (_, _) => action();
        return button;
    }

    private async Task RefreshQqVipAsync(QqProvider provider, CancellationToken ct)
    {
        if (!provider.HasSession) return;
        try
        {
            var issue = await provider.RefreshVipAsync(ct);
            if (issue is not null) Program.Log("QQ_VIP_STATUS_FAILED", new { type = issue });
            RefreshQqAccess();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private void RefreshQqAccess()
    {
        foreach (var list in Lists.Values)
            foreach (var row in list.Items.OfType<TrackRow>()) row.RefreshAccess();
        foreach (var row in Host.Player.DisplayPlaybackQueue.Where(row => row.IsQqTrack)) row.RefreshAccess();
        if (Host.Player.DisplayedPlayingSong is { IsQqTrack: true } current) current.RefreshAccess();
    }

    private Task RefreshQqAccountAsync() => RunQqAccountAsync(async (provider, ct) =>
    {
        if (!provider.HasSession)
        {
            ClearQqAccount();
            return;
        }
        await RefreshQqVipAsync(provider, ct);
        var profile = await provider.ProfileAsync(ct);
        ct.ThrowIfCancellationRequested();
        qqProfile = profile;
        RenderQqAccount();
        Host.AccountChanged();
        Program.Log("QQ_ACCOUNT", new { hasName = profile.Name.Length > 0, hasAvatar = profile.Avatar is not null });

        var own = await provider.OwnPlaylistsAsync(ct);
        ct.ThrowIfCancellationRequested();
        QqAccountPlaylist[] favorites = [];
        string favoriteStatus = "暂无收藏歌单";
        if (string.IsNullOrWhiteSpace(profile.EuIn))
        {
            favoriteStatus = "当前登录缺少收藏歌单所需的账号标识";
            Program.Log("QQ_FAVORITE_LISTS_UNAVAILABLE", new { reason = "missing-euin" });
        }
        else
        {
            try { favorites = await provider.FavoritePlaylistsAsync(ct); }
            catch (Exception error) when (error is InvalidDataException or IOException or HttpRequestException or JsonException)
            {
                favoriteStatus = "收藏歌单读取失败";
                Program.Log("QQ_FAVORITE_LISTS_FAILED", new { type = error.GetType().Name });
            }
        }
        ct.ThrowIfCancellationRequested();
        SetQqPlaylists(own, favorites, favoriteStatus);
        Program.Log("QQ_PLAYLISTS", new { own = own.Length, favorites = favorites.Length });
        qqAccountLoaded = true;
        _ = RefreshQqLikesAsync(provider, own);
    });

    private async Task RefreshQqLikesAsync(QqProvider provider, QqAccountPlaylist[] own)
    {
        CancelQqLikes();
        using var request = new CancellationTokenSource();
        qqLikesRequest = request;
        try
        {
            var mids = await provider.LikedMidsAsync(own, request.Token);
            if (request.IsCancellationRequested) return;
            SetQqLikes(mids);
            Program.Log("QQ_LIKED_TRACKS", new { count = mids.Count });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidDataException or IOException or HttpRequestException
                                      or JsonException or UnauthorizedAccessException or OperationCanceledException
                                      or ObjectDisposedException)
        {
            if (request.IsCancellationRequested) return;
            SetQqLikes(new(StringComparer.Ordinal));
            Program.Log("QQ_LIKED_TRACKS_UNAVAILABLE", new { type = error.GetType().Name });
        }
        finally
        {
            if (ReferenceEquals(qqLikesRequest, request)) qqLikesRequest = null;
        }
    }

    private void CancelQqLikes()
    {
        qqLikesRequest?.Cancel();
        qqLikesRequest = null;
    }

    private void SetQqPlaylists(IEnumerable<QqAccountPlaylist> own, IEnumerable<QqAccountPlaylist> favorites,
        string favoriteStatus = "")
    {
        foreach (var button in qqPlaylistNav.Keys.ToArray()) qqPlaylistNav.Remove(button);
        qqOwnNav.Children.Clear();
        qqFavoriteNav.Children.Clear();
        qqAccountLists.Clear();
        FillQqPlaylistNav(qqOwnNav, own);
        FillQqPlaylistNav(qqFavoriteNav, favorites);
        if (qqProfile is not null)
        {
            if (qqOwnNav.Children.Count == 0) AddQqPlaylistStatus(qqOwnNav, "暂无自建歌单");
            if (qqFavoriteNav.Children.Count == 0) AddQqPlaylistStatus(qqFavoriteNav, favoriteStatus);
        }
        if (qqPlaylistSection is not null) qqPlaylistSection.IsVisible = qqProfile is not null;
        if (CurrentPage != null) HighlightNavigation();
    }

    private static void AddQqPlaylistStatus(StackPanel host, string text) =>
        host.Children.Add(new TextBlock
        {
            Text = text, Classes = { "muted", "track-caption" },
            TextWrapping = TextWrapping.Wrap, Margin = new(8, 0, 8, 4)
        });

    private readonly Dictionary<Button, long> qqPlaylistNav = [];

    private void FillQqPlaylistNav(StackPanel host, IEnumerable<QqAccountPlaylist> lists)
    {
        foreach (var list in lists)
        {
            qqAccountLists[list.Id] = list;
            qqPlaylistCards[list.Id] = new QqCatalogCard(list.Id, list.Name, list.Favorite ? "收藏歌单" : "我的歌单",
                list.Cover, list.Songs);
            var artwork = QqArtwork(list.Cover, 28);
            var label = new TextBlock
            {
                Text = list.Name, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            var layout = new Grid { ColumnDefinitions = new("28,*"), ColumnSpacing = DesignTokens.Space2 };
            layout.Children.Add(artwork);
            Grid.SetColumn(label, 1);
            layout.Children.Add(label);
            var button = new Button
            {
                Classes = { "nav" }, Content = layout, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Command = new AsyncRelayCommand(() => OpenQqCollectionAsync(list.Id, ranking: false))
            };
            Avalonia.Automation.AutomationProperties.SetName(button, list.Name);
            qqPlaylistNav.Add(button, list.Id);
            navPlaylists.Add(button, list.Id);
            host.Children.Add(button);
        }
    }

    private void ClearQqAccount()
    {
        var privateDetail = qqAccountLists.ContainsKey(SelectedPlaylistId);
        qqProfile = null;
        CancelQqLikes();
        SetQqLikes(new(StringComparer.Ordinal));
        RefreshQqAccess();
        qqAccountLoaded = true;
        qqAccountStatus.Text = "";
        SetQqPlaylists([], []);
        qqLoginHost.Content = null;
        if (privateDetail && CurrentPage == DetailPage)
        {
            Navigate(CatalogPage, false);
            Fill(DetailPage, []);
        }
        RenderQqAccount();
        Host.AccountChanged();
    }

    private void OpenQqWebLogin()
    {
        if (TopLevel.GetTopLevel(Root) is not Window owner) return;
        var window = QqWebLoginWindow.TryCreate(owner, AdoptQqWebSessionAsync,
            message =>
            {
                ShowQqCookieImport();
                qqAccountStatus.Text = message;
            }, out var reason);
        if (window is null)
        {
            ShowQqCookieImport();
            qqAccountStatus.Text = $"{reason}，请使用粘贴 Cookie 登录";
            Program.Log("QQ_WEBVIEW_UNAVAILABLE", new { reason });
            return;
        }
        window.Show(owner);
    }

    // Same validation chain as the paste form: ImportCookieAsync proves the credential before it is stored.
    private async Task<bool> AdoptQqWebSessionAsync(string cookie)
    {
        var provider = Host.Adapter.GetQq();
        try
        {
            var session = await provider.ImportCookieAsync(cookie, CancellationToken.None);
            Host.Adapter.StoreQqSession(provider, session);
            Program.Log("QQ_WEBVIEW_LOGIN", new
            {
                nickname = !string.IsNullOrWhiteSpace(session.Nickname),
                euin = !string.IsNullOrWhiteSpace(session.EuIn)
            });
        }
        catch (Exception error) when (error is InvalidDataException or IOException or JsonException
                                          or HttpRequestException)
        {
            Program.Log("QQ_WEBVIEW_LOGIN_REJECTED", new { type = error.GetType().Name });
            return false;
        }
        qqAccountLoaded = false;
        CancelQqLikes();
        SetQqLikes(new(StringComparer.Ordinal));
        qqAccountStatus.Text = "已登录，正在读取歌单…";
        RenderQqAccount();
        _ = RefreshQqAccountAsync();
        return true;
    }

    private void ShowQqCookieImport()
    {
        qqAccountStatus.Text = "复制浏览器里 y.qq.com 的 Cookie，粘贴到下方";
        var hint = new TextBlock
        {
            Text = "获取方式：浏览器登录 y.qq.com → F12 → Application → Cookies → y.qq.com，" +
                   "复制 uin 与 qm_keyst（也可以整段 Cookie 一起复制）。",
            Classes = { "muted", "track-caption" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 520
        };
        var input = new TextBox
        {
            PlaceholderText = "粘贴 QQ 音乐登录凭据",
            PasswordChar = '●',
            Height = 78, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = DesignTokens.Space2 };
        row.Children.Add(GhostButton("验证并登录", () =>
        {
            var raw = input.Text ?? "";
            input.Text = "";
            _ = SignInQqWithCookieAsync(raw);
        }));
        row.Children.Add(GhostButton("取消", () =>
        {
            qqLoginHost.Content = null;
            qqAccountStatus.Text = "";
        }));
        qqLoginHost.Content = new StackPanel { Spacing = DesignTokens.Space2, Children = { hint, input, row } };
    }

    private Task SignInQqWithCookieAsync(string raw) => RunQqAccountAsync(async (provider, ct) =>
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            qqAccountStatus.Text = "先把浏览器里的 Cookie 粘贴进来";
            return;
        }
        qqAccountStatus.Text = "正在校验 Cookie…";
        var session = await provider.ImportCookieAsync(raw, ct);
        ct.ThrowIfCancellationRequested();
        Host.Adapter.StoreQqSession(provider, session);
        CancelQqLikes();
        SetQqLikes(new(StringComparer.Ordinal));
        qqLoginHost.Content = null;
        qqAccountLoaded = false;
        qqAccountStatus.Text = "已登录，正在读取歌单…";
        Program.Log("QQ_COOKIE_LOGIN", new
        {
            nickname = !string.IsNullOrWhiteSpace(session.Nickname),
            euin = !string.IsNullOrWhiteSpace(session.EuIn)
        });
    });

    private async Task RunQqAccountAsync(Func<QqProvider, CancellationToken, Task> action)
    {
        CancelQqAccount();
        using var request = new CancellationTokenSource();
        qqAccountRequest = request;
        qqAccountStatus.Text = "";
        try { await action(Host.Adapter.GetQq(), request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested)
                qqAccountStatus.Text = error is UnauthorizedAccessException
                    ? "QQ 音乐登录已失效，已切回游客模式"
                    : "QQ 音乐账号暂时不可用，仍可作为游客使用";
            Program.Log("QQ_ACCOUNT_FAILED", new { type = error.GetType().Name });
        }
        finally
        {
            if (ReferenceEquals(qqAccountRequest, request))
            {
                qqAccountRequest = null;
                if (qqLoginHost.Content is not null) qqLoginHost.Content = null;
            }
        }
        if (CurrentPage == qqAccountPage && ReferenceEquals(Host.Workspace, this) && qqAccountRequest == null &&
            !qqAccountLoaded && !qqAccountRetried && Host.Adapter.GetQq().HasSession)
        {
            qqAccountRetried = true;
            try { await RefreshQqAccountAsync(); }
            finally { qqAccountRetried = false; }
        }
    }

    private bool qqAccountRetried;

    private void CancelQqAccount()
    {
        var request = qqAccountRequest;
        qqAccountRequest = null;
        request?.Cancel();
        qqLoginHost.Content = null;
    }

    internal void DisposeQq()
    {
        Host.Adapter.QqSessionExpired -= ClearQqAccount;
        CancelQqLikes();
        CancelQqAccount();
    }
}
