using HuayuanMusic.Provider.Kugou;
using HuayuanMusic.Provider.Contracts;

namespace HuayuanPreview;

internal sealed partial class P2AWorkspace
{
    internal DesktopAccount? Profile { get; private set; }
    internal HashSet<string> DesktopFavorites { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal async Task LoadDesktopProfileAsync(CancellationToken ct)
    {
        var key = AccountKey;
        try
        {
            var profile = await DesktopCall((gateway, token) => gateway.ReadDesktopAccountAsync(token), ct);
            if (key == AccountKey && Connected)
            {
                Profile = profile;
                Changed?.Invoke();
                Program.Log("DESKTOP_PROFILE_STATUS", new { profile = profile != null, avatar = profile?.Avatar != null });
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Program.Log("DESKTOP_PROFILE_UNAVAILABLE", new { type = error.GetType().Name });
        }
    }

    private readonly SessionRequests desktopRequests = new();

    private async Task<T> RunDesktopRequest<T>(Func<CancellationToken,Task<T>> send, CancellationToken ct)
    {
        var lifetime = desktopRequests.Capture();
        var generation = core.Kugou.Generation;
        var result = await SessionRequests.RunAsync(lifetime, ct, token => Task.Run(() =>
        {
            if (generation != core.Kugou.Generation) throw new UnauthorizedAccessException("酷狗会话已变更");
            return send(token);
        }, token));
        if (generation != core.Kugou.Generation) throw new UnauthorizedAccessException("酷狗会话已变更");
        return result;
    }

    internal Task<T> DesktopCall<T>(Func<DirectSdkGateway, CancellationToken, Task<T>> operation, CancellationToken ct) =>
        RunDesktopRequest(token => core.Kugou.UseDesktopCatalogAsync(gateway => operation(gateway, token), token), ct);

    internal async Task<CatalogTrack[]> DesktopCollectionAsync(DesktopCatalogItem item, CancellationToken ct)
    {
        var generation = core.Kugou.Generation;
        var rows = await desktopRequests.Catalog.ReadAsync($"collection/{generation}/{item.Kind}", item.Id, 0, ct,
            token => DesktopCall((gateway, active) => gateway.ReadDesktopCollectionAsync(item, active), token),
            value => value.ToArray());
        if (generation != core.Kugou.Generation) throw new UnauthorizedAccessException("酷狗会话已变更");
        return rows;
    }

    internal Task<SearchPage> FindDesktopSongs(string query, CancellationToken ct) =>
        RunDesktopRequest(token => core.Kugou.SearchAsync(query, size: 30, ct: token), ct);

    private readonly SemaphoreSlim coverSearchSlots = new(2);
    private readonly Dictionary<string, Task<string?>> lazyTrackCovers = new(StringComparer.OrdinalIgnoreCase);
    private string? lazyCoverAccount;

    internal async Task<string?> FindVisibleTrackCoverAsync(string account, string trackId, string name, string singer,
        CancellationToken visible)
    {
        if (!Connected || account != AccountKey || visible.IsCancellationRequested) return null;
        if (lazyCoverAccount != account)
        {
            lazyTrackCovers.Clear();
            lazyCoverAccount = account;
        }
        if (lazyTrackCovers.TryGetValue(trackId, out var existing)) return await existing.WaitAsync(visible);
        await coverSearchSlots.WaitAsync(visible);
        try
        {
            visible.ThrowIfCancellationRequested();
            if (!Connected || account != AccountKey) return null;
            if (lazyTrackCovers.TryGetValue(trackId, out existing)) return await existing.WaitAsync(visible);
            var lookup = SearchTrackCoverAsync();
            lazyTrackCovers.Add(trackId, lookup);
            return await lookup;
        }
        finally { coverSearchSlots.Release(); }

        async Task<string?> SearchTrackCoverAsync()
        {
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var query = string.Join(" ", new[] { name, singer }.Where(value => !string.IsNullOrWhiteSpace(value)));
                if (query.Length == 0) return null;
                var page = await Task.Run(() => core.Kugou.SearchAsync(query, size: 15, ct: deadline.Token), deadline.Token);
                var cover = page.Tracks.FirstOrDefault(track => string.Equals(track.Id, trackId,
                    StringComparison.OrdinalIgnoreCase) && track.Cover is not null)?.Cover;
                Program.Log("R35_TRACK_COVER", new { hit = cover is not null });
                return Connected && account == AccountKey ? cover : null;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Program.Log("R35_TRACK_COVER", new { hit = false, type = error.GetType().Name });
                return null;
            }
        }
    }

    internal async Task LoadDesktopFavoritesAsync(CancellationToken ct)
    {
        var key = AccountKey;
        if (key == null) return;
        try
        {
            var id = await DesktopCall((gateway, token) => gateway.ReadDesktopFavoritesIdAsync(token), ct);
            if (key != AccountKey || ct.IsCancellationRequested) return;
            var favorite = Snapshot?.Playlists.SingleOrDefault(list => list.ProviderPlaylistId == id);
            if (favorite == null) return;
            DesktopFavorites.Clear();
            DesktopFavorites.UnionWith(favorite.Tracks.Select(track => track.ProviderTrackId));
            Changed?.Invoke();
            Program.Log("DESKTOP_FAVORITES_READ", new { count = DesktopFavorites.Count });
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Program.Log("DESKTOP_FAVORITES_UNAVAILABLE", new { type = error.GetType().Name });
        }
    }

    internal bool CanToggleDesktopFavorite(string trackKey) =>
        Connected && AccountKey is { } key &&
        trackKey.StartsWith("kugou-concept:" + key + ":", StringComparison.Ordinal);

    internal async Task<bool> ToggleDesktopFavoriteAsync(string trackKey, CancellationToken ct)
    {
        var key = AccountKey;
        if (!CanToggleDesktopFavorite(trackKey))
            throw new UnauthorizedAccessException("歌曲不属于当前酷狗账号");
        var id = trackKey[(trackKey.LastIndexOf(':') + 1)..];
        var liked = await DesktopCall((gateway, token) => gateway.AccountCacheKey == key
            ? gateway.ToggleDesktopFavoriteAsync(id, token)
            : throw new UnauthorizedAccessException("收藏账号已切换"), ct);
        if (key != AccountKey || !Connected) throw new UnauthorizedAccessException("收藏账号已切换或断开");
        if (liked) DesktopFavorites.Add(id); else DesktopFavorites.Remove(id);
        return liked;
    }

    internal bool IsDesktopFavorite(string trackKey) =>
        AccountKey is { } key && trackKey.StartsWith("kugou-concept:" + key + ":", StringComparison.Ordinal) &&
        DesktopFavorites.Contains(trackKey[(trackKey.LastIndexOf(':') + 1)..]);
}
