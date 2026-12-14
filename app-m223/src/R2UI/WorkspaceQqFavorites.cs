using System.Text.Json;
using HuayuanMusic.Provider.Qq;

namespace HuayuanPreview.R2;

public sealed partial class WorkspaceState
{
    private QqFavoriteLibrary? qqFavoriteLibrary;
    private CancellationTokenSource? qqLikesRequest;
    private FavoriteSync? qqLikesSync;
    private readonly Dictionary<string, QqTrack> qqLikedTracks = new(StringComparer.Ordinal);
    private HashSet<string> qqLikedMids = new(StringComparer.Ordinal);
    private int qqLikeFailures;
    private long qqLikeRevision;
    private bool qqLikesStopping;

    internal bool QqLikePending(string? mid) => mid != null && qqLikesSync?.IsPending(mid) == true;

    internal bool IsQqLiked(string? mid) => mid is not null &&
        (qqLikesSync?.IsFavorite(mid) ?? qqLikedMids.Contains(mid));

    internal void ToggleQqLikes(TrackRow[] rows)
    {
        if (!Program.Desktop || qqLikesStopping) return;
        var provider = Host.Adapter.GetQq();
        if (qqLikesRequest != null)
        {
            Host.Player.Notify("正在核对 QQ 喜欢歌单，请稍后再试");
            return;
        }
        if (!provider.HasSession)
        {
            Host.Player.Notify("请先登录 QQ 音乐，再同步红心");
            return;
        }

        if (provider.FavoriteWriteRefusal is long code)
        {
            Host.Player.Notify($"QQ 音乐未接受红心写入（{code}），当前会话仅可刷新");
            return;
        }
        if (qqLikeFailures >= 3)
        {
            Host.Player.Notify("QQ 红心暂为只读，请重新登录后再试");
            return;
        }

        if (!provider.IsCurrentFavoriteLibrary(qqFavoriteLibrary) || qqLikesSync is not { } sync)
        {
            Host.Player.Notify("QQ 喜欢列表尚未核对，请在我的账号页刷新后再试");
            _ = RefreshQqLikesAsync(provider);
            return;
        }

        var tracks = rows.Select(row => row.QqSource).OfType<QqTrack>()
            .Where(track => track.SongId > 0).DistinctBy(track => track.Mid, StringComparer.Ordinal).ToArray();
        if (tracks.Length == 0)
        {
            Host.Player.Notify("该曲目缺少 QQ 歌曲标识，红心未同步");
            return;
        }
        foreach (var track in tracks)
        {
            qqLikeRevision++;
            qqLikedTracks[track.Mid] = track;
            sync.Toggle(track.Mid);
        }
    }

    private async Task RefreshQqLikesAsync(QqProvider provider, bool manual = false, QqPlaylistIndex? index = null)
    {
        if (qqLikesStopping || qqLikesRequest is not null || qqLikesSync?.HasPending == true)
        {
            if (manual) Host.Player.Notify("正在同步，请稍后刷新");
            return;
        }
        using var request = new CancellationTokenSource();
        qqLikesRequest = request;
        var revision = qqLikeRevision;
        try
        {
            var library = index == null ? await provider.LoadFavoriteLibraryAsync(request.Token)
                : await provider.LoadFavoriteLibraryAsync(index, request.Token);
            if (request.IsCancellationRequested || revision != qqLikeRevision) return;
            if (library is null || !provider.IsCurrentFavoriteLibrary(library))
            {
                if (manual) Host.Player.Notify("未找到唯一的 QQ 系统喜欢歌单，暂不能同步");
                ResetQqLikes();
                return;
            }
            qqFavoriteLibrary = library;
            qqLikedMids = new(library.Tracks, StringComparer.Ordinal);
            qqLikesSync ??= CreateQqLikesSync(provider);
            RefreshQqFavoriteRows(null);
            if (manual) Host.Player.Notify("已刷新 QQ 音乐红心");
            Program.Log("QQ_LIKED_TRACKS", new { count = qqLikedMids.Count, systemDirectory = library.Playlist.DirectoryId == 201 });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidDataException or IOException or HttpRequestException
                                      or JsonException or UnauthorizedAccessException or OperationCanceledException or ObjectDisposedException)
        {
            if (manual && !request.IsCancellationRequested) Host.Player.Notify("刷新 QQ 红心失败，保留上次记录");
            if (!request.IsCancellationRequested)
                Program.Log("QQ_LIKED_TRACKS_UNAVAILABLE", new { type = error.GetType().Name });
        }
        finally
        {
            if (ReferenceEquals(qqLikesRequest, request)) qqLikesRequest = null;
        }
    }

    private FavoriteSync CreateQqLikesSync(QqProvider provider)
    {
        FavoriteSync sync = null!;
        bool IsActive() => ReferenceEquals(qqLikesSync, sync) && provider.IsCurrentFavoriteLibrary(qqFavoriteLibrary);
        sync = new FavoriteSync(qqLikedMidsContains, _ => IsActive() && provider.FavoriteWriteRefusal == null && qqLikeFailures < 3, null,
            RefreshQqFavoriteRows,
            (_, error) =>
            {
                if (!IsActive()) return;
                var failure = error as QqFavoriteWriteRejectedException;
                Program.Log("QQ_FAVORITE_WRITE_FAILED", new {
                    type = error?.GetType().Name ?? "UnexpectedState",
                    stage = failure?.Stage.ToString(), code = failure?.Code
                });
                if (provider.FavoriteWriteRefusal is long code)
                {
                    Host.Player.Notify($"QQ 音乐未接受红心写入（{code}），当前会话仅可刷新");
                    return;
                }
                var message = failure?.Stage switch
                {
                    QqFavoriteFailure.Identity => "QQ 歌曲身份核对失败，未写入",
                    QqFavoriteFailure.Status when failure.Code is not null => $"QQ 红心查询失败（{failure.Code}），未发起写入",
                    QqFavoriteFailure.Status => "QQ 红心状态不明，未发起写入",
                    QqFavoriteFailure.Confirmation when failure.Code is not null => $"QQ 已提交，回读失败（{failure.Code}），请刷新云端红心",
                    QqFavoriteFailure.Confirmation => "QQ 已提交，未能确认结果，请刷新云端红心",
                    QqFavoriteFailure.InvalidReply => "QQ 红心响应不完整",
                    QqFavoriteFailure.LibraryChanged => "QQ 喜欢歌单已变化",
                    QqFavoriteFailure.NotReflected => "QQ 返回成功，但云端红心尚未更新",
                    null => "QQ 红心未确认，请刷新云端红心",
                    _ => $"QQ 未确认红心操作（{failure.Code}）"
                };
                Host.Player.Notify(qqLikeFailures >= 3 ? message + "，已切为只读" : message);
            },
            async (mid, target, ct) =>
            {
                try
                {
                    var result = await provider.SetLikedAsync(qqFavoriteLibrary!, qqLikedTracks[mid], target, ct);
                    ct.ThrowIfCancellationRequested();
                    if (!IsActive() || !provider.IsCurrentFavoriteLibrary(result)) throw new OperationCanceledException();
                    qqFavoriteLibrary = result;
                    qqLikedMids = new(result.Tracks, StringComparer.Ordinal);
                    qqLikeFailures = 0;
                    return qqLikedMids.Contains(mid);
                }
                catch
                {
                    if (IsActive() && ++qqLikeFailures == 3)
                        Program.Log("QQ_FAVORITE_WRITE_CIRCUIT", new { readOnly = true });
                    throw;
                }
            }, StringComparer.Ordinal);
        return sync;

        bool qqLikedMidsContains(string mid) => qqLikedMids.Contains(mid);
    }

    private void RefreshQqFavoriteRows(string? mid)
    {
        bool Matches(TrackRow row) => row.IsQqTrack && (mid is null || row.QqSource?.Mid == mid);
        foreach (var list in Lists.Values)
            foreach (var row in list.Items.OfType<TrackRow>().Where(Matches)) row.RefreshFavorite();
        foreach (var row in Host.Player.DisplayPlaybackQueue.Where(Matches)) row.RefreshFavorite();
        if (Host.Player.DisplayedPlayingSong is { } current && Matches(current)) current.RefreshFavorite();
    }

    private void ResetQqLikes()
    {
        qqLikeRevision++;
        qqLikesRequest?.Cancel();
        qqLikesRequest = null;
        var previous = qqLikesSync;
        qqLikesSync = null;
        qqFavoriteLibrary = null;
        qqLikedMids.Clear();
        qqLikedTracks.Clear();
        qqLikeFailures = 0;
        previous?.Cancel();
        RefreshQqFavoriteRows(null);
    }

    internal Task FinishQqLikesAsync()
    {
        qqLikesStopping = true;
        qqLikesRequest?.Cancel();
        return qqLikesSync?.FinishAsync() ?? Task.CompletedTask;
    }
}
