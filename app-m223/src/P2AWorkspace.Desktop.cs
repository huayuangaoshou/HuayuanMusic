using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using HuayuanMusic.Provider.Kugou;
using KuGou.Net.Abstractions.Models;

namespace HuayuanPreview;

internal sealed partial class P2AWorkspace
{
    private CancellationTokenSource? desktopLogin;
    private CancellationTokenSource? startupPlaylistRead;
    private readonly SemaphoreSlim playlistSnapshotWrite = new(1, 1);
    private Image? desktopQr;
    private Button? desktopLoginButton, desktopCancelButton, desktopRefreshButton, desktopDisconnectButton;

    private Control BuildDesktopAccountPage()
    {
        var actions = new WrapPanel();
        Button Add(string label, Action run)
        {
            var button = new Button { Content = label, Margin = new Thickness(0, 0, 8, 8) };
            button.Click += (_, _) => run();
            actions.Children.Add(button);
            return button;
        }

        desktopLoginButton = Add("扫码登录", () => Pending = ConnectDesktopAsync(true));
        desktopCancelButton = Add("取消扫码", CancelDesktopOperations);
        desktopRefreshButton = Add("刷新歌单", () => Pending = RefreshAsync());
        desktopDisconnectButton = Add("断开账号", () => Pending = CloseDesktopConnectionAsync());
        desktopQr = new Image { Width = 220, Height = 220, IsVisible = false };
        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(12),
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = "酷狗概念版账号", FontSize = 21 },
                    accountStatus, actions, desktopQr
                }
            }
        };
    }

    private void UpdateDesktopAccountControls()
    {
        desktopLoginButton!.IsVisible = !Connected && !transitioning;
        desktopCancelButton!.IsVisible = desktopLogin != null;
        desktopRefreshButton!.IsVisible = Connected && !transitioning && read == null;
        desktopDisconnectButton!.IsVisible = Connected && !transitioning;
    }

    internal void NotifyRestoredDesktopCatalog() => Changed?.Invoke();

    internal Task RestoreDesktopConnectionAsync() => Pending = ConnectDesktopAsync(false);

    internal sealed record PreparedConnection(DirectSdkGateway Gateway, DesktopAccount? Profile,
        string? FavoritesId, PlatformPlaylistSnapshot? Snapshot);

    internal static async Task<PreparedConnection?> PrepareDesktopConnectionAsync(CancellationToken ct)
    {
        if (R2.DesktopPreferences.Behavior.Kugou != R2.DesktopDlcState.Enabled) return null;
        Program.StartupMark("catalog_restore_started");
        DirectSdkGateway? gateway = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            var started = Program.StartupElapsedMs;
            gateway = DirectSdkGateway.CreateDesktopSession();
            Program.StartupSpan("kugou_connection_prepare", started);
            if (gateway.AccountCacheKey is not { } key) return null;

            started = Program.StartupElapsedMs;
            DesktopAccount? profile = null;
            string? favorites = null;
            try { profile = await gateway.ReadDesktopAccountAsync(ct).ConfigureAwait(false); }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            { Program.Log("DESKTOP_PROFILE_UNAVAILABLE", new { type = error.GetType().Name }); }
            try { favorites = await gateway.ReadDesktopFavoritesIdAsync(ct).ConfigureAwait(false); }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            { Program.Log("DESKTOP_FAVORITES_UNAVAILABLE", new { type = error.GetType().Name }); }
            Program.StartupSpan("kugou_account_refresh", started);
            ct.ThrowIfCancellationRequested();
            var result = new PreparedConnection(gateway, profile, favorites, PlatformPlaylistSnapshotStore.LoadLatest(key));
            gateway = null;
            return result;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Program.Log("DESKTOP_CONNECT_FAILED", new { type = error.GetType().Name });
            return null;
        }
        finally { gateway?.Dispose(); }
    }

    internal Task AttachStartupConnectionAsync(Task<PreparedConnection?> preparation, CancellationToken ct) =>
        Pending = AttachPreparedConnectionAsync(preparation, ct);

    private string? startupFavoritesId;

    private async Task AttachPreparedConnectionAsync(Task<PreparedConnection?> preparation, CancellationToken ct)
    {
        if (transitioning || Connected)
        {
            (await preparation)?.Gateway.Dispose();
            return;
        }
        transitioning = true;
        DirectSdkGateway? gateway = null;
        try
        {
            var prepared = await preparation;
            gateway = prepared?.Gateway;
            if (prepared is null || ct.IsCancellationRequested ||
                R2.DesktopPreferences.Behavior.Kugou != R2.DesktopDlcState.Enabled) return;
            var started = Program.StartupElapsedMs;
            core.EnableKugou();
            await core.Kugou.ConnectSdkAsync(prepared.Gateway, ct);
            gateway = null;
            Program.StartupSpan("kugou_connection_restore", started);
            Snapshot = prepared.Snapshot;
            Profile = prepared.Profile;
            startupFavoritesId = prepared.FavoritesId;
            ApplyStartupFavorites();
            Report("已登录", "desktop-connected");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        { Program.Log("DESKTOP_CONNECT_FAILED", new { type = error.GetType().Name }); }
        finally
        {
            gateway?.Dispose();
            if (!Connected && core.Kugou.Enabled) await core.DisableKugouAsync();
            transitioning = false;
            UpdateDesktopAccountControls();
        }
    }

    private void ApplyStartupFavorites()
    {
        if (startupFavoritesId is not { } id || Snapshot?.Playlists.SingleOrDefault(list => list.ProviderPlaylistId == id) is not { } favorite)
            return;
        startupFavoritesId = null;
        DesktopFavorites.Clear();
        DesktopFavorites.UnionWith(favorite.Tracks.Select(track => track.ProviderTrackId));
    }

    private async Task<PlatformPlaylistSnapshot> SaveDesktopPlaylistSnapshotAsync(string key,
        IReadOnlyList<HuayuanMusic.Provider.Contracts.ProviderPlaylist> lists, CancellationToken ct)
    {
        await playlistSnapshotWrite.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                PlatformPlaylistSnapshotStore.Save(key, lists);
                return PlatformPlaylistSnapshotStore.LoadLatest(key) ?? throw new IOException("Snapshot readback missing");
            }, ct);
        }
        finally { playlistSnapshotWrite.Release(); }
    }

    internal Task RefreshStartupPlaylistsAsync(CancellationToken ct) =>
        Pending = RefreshStartupPlaylistsCoreAsync(ct);

    private async Task RefreshStartupPlaylistsCoreAsync(CancellationToken ct)
    {
        if (!Connected || AccountKey is not { } key || ct.IsCancellationRequested || read != null ||
            R2.DesktopPreferences.Behavior.Kugou != R2.DesktopDlcState.Enabled) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        startupPlaylistRead = cancel;
        var provider = core.Kugou;
        var generation = provider.Generation;
        var started = Program.StartupElapsedMs;
        bool Current() => !cancel.IsCancellationRequested && Connected && AccountKey == key &&
            ReferenceEquals(provider, core.Kugou) && provider.Generation == generation;
        try
        {
            // The live gateway serializes requests. The read-only worker must not hold its
            // lock while an explicit playback request resolves the restored track.
            var (lists, tracks) = await Task.Run(async () =>
            {
                using var reader = DirectSdkGateway.CreateDesktopSession();
                if (reader.AccountCacheKey != key) throw new UnauthorizedAccessException();
                var playlists = await reader.PlaylistsAsync(reader.Alias, cancel.Token).ConfigureAwait(false);
                var catalog = playlists.SelectMany(list => list.Tracks).Select(track => track.ProviderTrackId)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Select(reader.CatalogTrackForPlaylist).OfType<CatalogTrack>().ToArray();
                return (playlists, catalog);
            }, cancel.Token);
            Program.StartupSpan("kugou_playlist_refresh", started);
            if (!Current()) return;
            await DesktopCall(async (live, token) =>
            {
                if (live.AccountCacheKey != key) throw new UnauthorizedAccessException();
                await live.RestoreDesktopCatalogAsync(tracks, token).ConfigureAwait(false);
                return true;
            }, cancel.Token);
            if (!Current()) return;
            var snapshot = await SaveDesktopPlaylistSnapshotAsync(key, lists, cancel.Token);
            if (!Current()) return;
            Snapshot = snapshot;
            ApplyStartupFavorites();
            Changed?.Invoke();
            Program.Log("R36_CATALOG_BG_DONE", new { playlists = lists.Count, tracks = tracks.Length });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        { Program.Log("R36_CATALOG_BG_FAILED", new { type = error.GetType().Name }); }
        finally { startupPlaylistRead = null; }
    }

    internal Task StartDesktopQrAsync() => Pending = ConnectDesktopAsync(true);

    private async Task ConnectDesktopAsync(bool allowQr)
    {
        if (R2.DesktopPreferences.Behavior.Kugou != R2.DesktopDlcState.Enabled || transitioning || Connected)
            return;
        transitioning = true;
        using var login = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        desktopLogin = login;
        DirectSdkGateway? gateway = null;
        Bitmap? image = null;
        var connectionStarted = allowQr ? 0 : Program.StartupElapsedMs;
        try
        {
            gateway = allowQr ? DirectSdkGateway.CreateDesktopQrSession() : DirectSdkGateway.CreateDesktopSession();
            gateway.OneSongDiagnostic += phase => Program.Log("DESKTOP_SDK_AUDIO", new { phase });
            if (!allowQr && !gateway.LoggedIn)
                return;
            Report("正在连接酷狗", "desktop-connect");
            core.EnableKugou();
            await core.Kugou.ConnectSdkAsync(gateway, login.Token);
            gateway = null;
            if (!Connected)
            {
                var challenge = await core.Kugou.BeginQrAsync(login.Token);
                if (challenge.ImageBytes == null)
                    throw new InvalidDataException("酷狗未返回登录二维码");
                using var pixels = new MemoryStream(challenge.ImageBytes);
                image = new Bitmap(pixels);
                desktopQr!.Source = image;
                desktopQr.IsVisible = true;
                Report("请使用酷狗扫码登录", "desktop-qr");
                while (!Connected)
                {
                    var result = await core.Kugou.PollQrAsync(login.Token);
                    if (result == QrLoginStatus.Expired)
                        throw new TimeoutException("登录二维码已过期");
                    if (result == QrLoginStatus.Success)
                        break;
                    await Task.Delay(TimeSpan.FromSeconds(2), login.Token);
                }
                if (Connected)
                {
                    try { core.Kugou.SaveDirectLogin(); }
                    catch (Exception error)
                    {
                        Program.Log("DESKTOP_SAVE_LOGIN_FAILED", new { type = error.GetType().Name });
                    }
                }
            }
            if (!Connected)
                throw new UnauthorizedAccessException("酷狗未建立登录会话");
            if (AccountKey is { } key) Snapshot = PlatformPlaylistSnapshotStore.LoadLatest(key);
            Report("已登录", "desktop-connected");
        }
        catch (OperationCanceledException) { Report("登录已取消或超时", "desktop-cancel"); }
        catch (Exception error)
        {
            Program.Log("DESKTOP_CONNECT_FAILED", new { type = error.GetType().Name });
            Report("登录失败，可重新扫码", "desktop-connect-failed");
        }
        finally
        {
            gateway?.Dispose();
            desktopQr!.Source = null;
            desktopQr.IsVisible = false;
            image?.Dispose();
            desktopLogin = null;
            if (!Connected && core.Kugou.Enabled)
                await core.DisableKugouAsync();
            transitioning = false;
            UpdateDesktopAccountControls();
            if (!allowQr) Program.StartupSpan("kugou_connection_restore", connectionStarted);
        }
        if (Connected && !login.IsCancellationRequested)
        {
            var phaseStarted = allowQr ? 0 : Program.StartupElapsedMs;
            await RefreshAsync();
            if (!allowQr) Program.StartupSpan("kugou_playlist_refresh", phaseStarted);
            phaseStarted = allowQr ? 0 : Program.StartupElapsedMs;
            await LoadDesktopProfileAsync(login.Token);
            await LoadDesktopFavoritesAsync(login.Token);
            if (!allowQr) Program.StartupSpan("kugou_account_refresh", phaseStarted);
            if (core.Kugou.LoggedIn)
                ConceptVipAutoClaim.ScheduleAfterLoginAsync(core);
        }
    }

    internal void CancelDesktopOperations()
    {
        desktopLogin?.Cancel();
        read?.Cancel();
        startupPlaylistRead?.Cancel();
    }

    internal async Task CloseDesktopConnectionAsync()
    {
        desktopRequests.Invalidate();
        CancelDesktopOperations();
        transitioning = true;
        try
        {
            core.Kugou.CancelPlaylistDetails();
            artwork.Revoke();
            if (core.Kugou.Enabled)
                await core.DisableKugouAsync();
            Snapshot = null;
            Profile = null;
            startupFavoritesId = null;
            DesktopFavorites.Clear();
        }
        finally
        {
            transitioning = false;
            Report("已断开", "desktop-disconnect");
        }
    }
}
