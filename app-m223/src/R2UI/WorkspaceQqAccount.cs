using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using HuayuanMusic.Provider.Qq;

namespace HuayuanPreview.R2;

public sealed partial class WorkspaceState
{
    private readonly StackPanel qqAccountBody = new() { Spacing = DesignTokens.Space3 };
    private readonly ContentControl qqQrHost = new() { HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock qqAccountStatus = new() { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel qqOwnNav = new() { Spacing = 2 };
    private readonly StackPanel qqFavoriteNav = new() { Spacing = 2 };
    private readonly Dictionary<long, QqAccountPlaylist> qqAccountLists = [];
    private R2Page? qqAccountPage;
    private StackPanel? qqPlaylistSection;
    private CancellationTokenSource? qqAccountRequest;
    private QqProfile? qqProfile;
    private bool qqAccountLoaded;

    internal string QqAccountLabel => qqProfile?.Name is { Length: > 0 } name ? name : "登录 QQ 音乐";

    private void InitializeQqAccount(StackPanel nav)
    {
        var body = new StackPanel
        {
            Spacing = DesignTokens.Space3,
            Children = { qqAccountBody, qqAccountStatus, qqQrHost }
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
        if (!qqAccountLoaded && qqAccountRequest == null) _ = RefreshQqAccountAsync();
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
            actions.Children.Add(GhostButton("扫码登录", () => _ = SignInQqAsync()));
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

    private Task RefreshQqAccountAsync() => RunQqAccountAsync(async (provider, ct) =>
    {
        if (!provider.HasSession)
        {
            ClearQqAccount();
            return;
        }
        var profile = await provider.ProfileAsync(ct);
        ct.ThrowIfCancellationRequested();
        qqProfile = profile;
        RenderQqAccount();
        Host.AccountChanged();
        Program.Log("QQ_ACCOUNT", new { hasName = profile.Name.Length > 0, hasAvatar = profile.Avatar is not null });

        var own = await provider.OwnPlaylistsAsync(ct);
        ct.ThrowIfCancellationRequested();
        QqAccountPlaylist[] favorites = [];
        try { favorites = await provider.FavoritePlaylistsAsync(ct); }
        catch (Exception error) when (error is InvalidDataException or IOException or HttpRequestException or JsonException)
        { Program.Log("QQ_FAVORITE_LISTS_FAILED", new { type = error.GetType().Name }); }
        ct.ThrowIfCancellationRequested();
        SetQqPlaylists(own, favorites);
        Program.Log("QQ_PLAYLISTS", new { own = own.Length, favorites = favorites.Length });
        qqAccountLoaded = true;
    });

    private void SetQqPlaylists(IEnumerable<QqAccountPlaylist> own, IEnumerable<QqAccountPlaylist> favorites)
    {
        foreach (var button in qqPlaylistNav.Keys.ToArray()) qqPlaylistNav.Remove(button);
        qqOwnNav.Children.Clear();
        qqFavoriteNav.Children.Clear();
        qqAccountLists.Clear();
        FillQqPlaylistNav(qqOwnNav, own);
        FillQqPlaylistNav(qqFavoriteNav, favorites);
        if (qqPlaylistSection is not null) qqPlaylistSection.IsVisible = qqAccountLists.Count > 0;
        if (CurrentPage != null) HighlightNavigation();
    }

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
        qqAccountLoaded = true;
        qqAccountStatus.Text = "";
        SetQqPlaylists([], []);
        qqQrHost.Content = null;
        if (privateDetail && CurrentPage == DetailPage)
        {
            Navigate(CatalogPage, false);
            Fill(DetailPage, []);
        }
        RenderQqAccount();
        Host.AccountChanged();
    }

    private async Task SignInQqAsync() => await RunQqAccountAsync(async (provider, ct) =>
    {
        qqAccountStatus.Text = "正在获取二维码…";
        var qr = await provider.CreateQrAsync(ct);
        ct.ThrowIfCancellationRequested();
        using var png = new MemoryStream(qr.Png);
        var image = new Image
        {
            Source = new Bitmap(png), Width = 188, Height = 188, Stretch = Stretch.Uniform
        };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
        qqQrHost.Content = image;
        qqAccountStatus.Text = "请使用手机 QQ 扫码登录（扫码后需在手机上确认）";
        Program.Log("QQ_QR_READY", new { bytes = qr.Png.Length });
        for (var attempt = 0; attempt < 90; attempt++)
        {
            await Task.Delay(2000, ct);
            var poll = await provider.PollQrAsync(qr.Token, ct);
            ct.ThrowIfCancellationRequested();
            if (poll.Code == 66) continue;
            if (poll.Code == 67)
            {
                qqAccountStatus.Text = "已扫码，请在手机上确认登录";
                continue;
            }
            if (poll.Code == 65)
            {
                qqAccountStatus.Text = "二维码已过期，请重新获取";
                qqQrHost.Content = null;
                return;
            }
            if (poll.Code == 1)
            {
                qqAccountStatus.Text = "已在手机上取消登录";
                qqQrHost.Content = null;
                return;
            }
            if (poll.Code != 0)
            {
                qqAccountStatus.Text = "登录状态异常（" + poll.Code.ToString(CultureInfo.InvariantCulture) + "），请重试";
                Program.Log("QQ_QR_CODE", new { code = poll.Code });
                qqQrHost.Content = null;
                return;
            }
            qqAccountStatus.Text = "已确认，正在登录…";
            qqQrHost.Content = null;
            var session = await provider.CompleteLoginAsync(poll.Sigx, poll.Uin, ct);
            Host.Adapter.StoreQqSession(provider, session);
            Program.Log("QQ_LOGIN", new
            {
                expires = session.ExpiresAt > 0,
                euin = !string.IsNullOrWhiteSpace(session.EuIn),
                nickname = !string.IsNullOrWhiteSpace(session.Nickname),
                avatar = !string.IsNullOrWhiteSpace(session.Avatar)
            });
            qqAccountLoaded = false;
            qqAccountStatus.Text = "已登录，正在读取歌单…";
            return;
        }
        qqAccountStatus.Text = "二维码已失效，请重新获取";
        qqQrHost.Content = null;
    });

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
            qqQrHost.Content = null;
            qqAccountStatus.Text = "";
        }));
        qqQrHost.Content = new StackPanel { Spacing = DesignTokens.Space2, Children = { hint, input, row } };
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
        qqQrHost.Content = null;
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
                if (qqQrHost.Content is not null) qqQrHost.Content = null;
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
        qqQrHost.Content = null;
    }

    internal void DisposeQq()
    {
        Host.Adapter.QqSessionExpired -= ClearQqAccount;
        CancelQqAccount();
    }
}
