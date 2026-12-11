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

    internal bool IsQqLiked(string? mid) => mid is not null &&
        (qqLikesSync?.IsFavorite(mid) ?? qqLikedMids.Contains(mid));

    internal void ToggleQqLikes(TrackRow[] rows)
    {
        if (!Program.Desktop || qqLikesStopping) return;
        var provider = Host.Adapter.GetQq();
        if (!provider.HasSession)
        {
            Host.Player.Notify("请先登录 QQ 音乐，再同步红心");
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

    private async Task RefreshQqLikesAsync(QqProvider provider)
    {
        if (qqLikesStopping || qqLikesRequest is not null || qqLikesSync?.HasPending == true) return;
        using var request = new CancellationTokenSource();
        qqLikesRequest = request;
        var revision = qqLikeRevision;
        try
        {
            var library = await provider.LoadFavoriteLibraryAsync(request.Token);
            if (request.IsCancellationRequested || revision != qqLikeRevision || library is null) return;
            qqFavoriteLibrary = library;
            qqLikedMids = new(library.Tracks, StringComparer.Ordinal);
            qqLikesSync ??= CreateQqLikesSync(provider);
            RefreshQqFavoriteRows(null);
            Program.Log("QQ_LIKED_TRACKS", new { count = qqLikedMids.Count, systemDirectory = library.Playlist.DirectoryId == 201 });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidDataException or IOException or HttpRequestException
                                      or JsonException or UnauthorizedAccessException or OperationCanceledException or ObjectDisposedException)
        {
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
        sync = new FavoriteSync(qqLikedMidsContains, _ => IsActive() && qqLikeFailures < 3, null,
            RefreshQqFavoriteRows,
            (_, error) =>
            {
                if (!IsActive()) return;
                Program.Log("QQ_FAVORITE_WRITE_FAILED", new { type = error?.GetType().Name ?? "UnexpectedState" });
                Host.Player.Notify(qqLikeFailures == 3
                    ? "同步失败，已还原。QQ 红心已切为只读，重新登录后可再试"
                    : "同步失败，已还原");
            },
            async (mid, target, ct) =>
            {
                try
                {
                    await provider.SetLikedAsync(qqFavoriteLibrary!, qqLikedTracks[mid], target, ct);
                    if (IsActive())
                    {
                        if (target) qqLikedMids.Add(mid); else qqLikedMids.Remove(mid);
                        qqLikeFailures = 0;
                    }
                    return target;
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
        if (previous is not null) _ = previous.FinishAsync();
        RefreshQqFavoriteRows(null);
    }

    internal Task FinishQqLikesAsync()
    {
        qqLikesStopping = true;
        qqLikesRequest?.Cancel();
        return qqLikesSync?.FinishAsync() ?? Task.CompletedTask;
    }
}
