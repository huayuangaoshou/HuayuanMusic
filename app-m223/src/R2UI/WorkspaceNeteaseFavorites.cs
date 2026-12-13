using System.Globalization;
using System.Text.Json;
using HuayuanMusic.Provider.Netease;

namespace HuayuanPreview.R2;

public sealed partial class WorkspaceState
{
    private NeteaseFavoriteLibrary? neteaseFavoriteLibrary;
    private readonly HashSet<long> neteaseLikes = [];
    private FavoriteSync? neteaseLikesSync;
    private long neteaseLikeRevision;
    private int neteaseLikeFailures;
    private bool neteaseLikesStopping;

    internal bool NeteaseLikePending(long id) =>
        neteaseLikesSync?.IsPending(id.ToString(CultureInfo.InvariantCulture)) == true;

    internal bool IsNeteaseFavorite(long id) =>
        neteaseLikesSync?.IsFavorite(id.ToString(CultureInfo.InvariantCulture)) ?? neteaseLikes.Contains(id);

    private async Task RefreshNeteaseLikesAsync(NeteaseProvider provider, long uid, CancellationToken ct, bool manual = false)
    {
        if (neteaseLikesStopping || neteaseLikesSync?.HasPending == true) return;
        var revision = neteaseLikeRevision;
        try
        {
            var library = await provider.LoadFavoriteLibraryAsync(uid, ct);
            if (ct.IsCancellationRequested || !provider.IsCurrentFavoriteLibrary(library) ||
                neteaseProfile?.Id != uid || revision != neteaseLikeRevision) return;
            neteaseFavoriteLibrary = library;
            neteaseLikes.Clear();
            neteaseLikes.UnionWith(library!.Ids);
            neteaseLikesSync ??= CreateNeteaseLikesSync(provider);
            Host.RefreshNeteaseFavorites();
            if (manual) Host.Player.Notify(provider.CanWriteFavorites(library)
                ? "已刷新网易云红心" : "已刷新网易云红心，当前登录仅支持读取");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidDataException or IOException or HttpRequestException
                                      or OperationCanceledException or JsonException or ObjectDisposedException)
        {
            if (manual && !ct.IsCancellationRequested) Host.Player.Notify("刷新网易云红心失败，保留上次记录");
            Program.Log("NETEASE_LIKES_FAILED", new { type = error.GetType().Name });
        }
    }

    internal void ToggleNeteaseLikes(IEnumerable<long> trackIds)
    {
        if (!Program.Desktop || neteaseLikesStopping) return;
        var provider = Host.Adapter.GetNetease();
        if (neteaseAccountRequest != null)
        {
            Host.Player.Notify("正在核对网易云账号，请稍后再试");
            return;
        }
        if (!provider.HasSession)
        {
            Host.Player.Notify("请先登录网易云音乐，再同步红心");
            return;
        }
        if (neteaseLikeFailures >= 3)
        {
            Host.Player.Notify("网易云红心暂为只读，请重新登录后再试");
            return;
        }
        if (!provider.IsCurrentFavoriteLibrary(neteaseFavoriteLibrary) || neteaseLikesSync is not { } sync)
        {
            Host.Player.Notify("网易云喜欢列表尚未核对，请在我的账号页确认");
            return;
        }
        if (!provider.CanWriteFavorites(neteaseFavoriteLibrary))
        {
            Host.Player.Notify("当前网易云会话缺少红心写入所需的验证信息，请重新登录");
            return;
        }
        foreach (var id in trackIds.Where(id => id > 0).Distinct())
        {
            neteaseLikeRevision++;
            sync.Toggle(id.ToString(CultureInfo.InvariantCulture));
        }
    }

    private FavoriteSync CreateNeteaseLikesSync(NeteaseProvider provider)
    {
        FavoriteSync sync = null!;
        bool Active() => ReferenceEquals(neteaseLikesSync, sync) &&
            provider.IsCurrentFavoriteLibrary(neteaseFavoriteLibrary);
        sync = new FavoriteSync(key => neteaseLikes.Contains(ReadId(key)),
            _ => Active() && provider.CanWriteFavorites(neteaseFavoriteLibrary) && neteaseLikeFailures < 3,
            null, _ => Host.RefreshNeteaseFavorites(),
            (_, error) =>
            {
                if (!Active()) return;
                Program.Log("NETEASE_FAVORITE_WRITE_FAILED", new {
                    type = error?.GetType().Name ?? "UnexpectedState",
                    code = (error as NeteaseLikeRejectedException)?.Code
                });
                var message = error is NeteaseLikeRejectedException rejection
                    ? $"网易云未接受红心操作（{rejection.Code}）"
                    : "网易云红心未确认，请刷新云端红心";
                Host.Player.Notify(neteaseLikeFailures >= 3 ? message + "，已切为只读" : message);
            },
            async (key, target, ct) =>
            {
                var id = ReadId(key);
                try
                {
                    var result = await provider.SetLikedTrackAsync(neteaseFavoriteLibrary!, id, target, ct);
                    ct.ThrowIfCancellationRequested();
                    if (!Active() || !provider.IsCurrentFavoriteLibrary(result)) throw new OperationCanceledException();
                    neteaseFavoriteLibrary = result;
                    neteaseLikes.Clear();
                    neteaseLikes.UnionWith(result.Ids);
                    neteaseLikeFailures = 0;
                    return neteaseLikes.Contains(id);
                }
                catch
                {
                    if (Active() && ++neteaseLikeFailures == 3)
                        Program.Log("NETEASE_FAVORITE_WRITE_CIRCUIT", new { readOnly = true });
                    throw;
                }
            });
        return sync;

        static long ReadId(string key) => long.Parse(key, CultureInfo.InvariantCulture);
    }

    private void ResetNeteaseFavorites()
    {
        neteaseLikeRevision++;
        var previous = neteaseLikesSync;
        neteaseLikesSync = null;
        neteaseFavoriteLibrary = null;
        neteaseLikes.Clear();
        neteaseLikeFailures = 0;
        previous?.Cancel();
        Host.RefreshNeteaseFavorites();
    }

    internal Task FinishNeteaseLikesAsync()
    {
        neteaseLikesStopping = true;
        return neteaseLikesSync?.FinishAsync() ?? Task.CompletedTask;
    }
}
