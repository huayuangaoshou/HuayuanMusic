using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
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
        if (provider.FavoriteWriteRefusal != null || qqLikeFailures >= 3)
        {
            if (tracks.Length != 1 || rows.Length != 1)
                Host.Player.Notify("QQ 暂不支持批量同步，请单独选择一首歌");
            else if (sync.HasPending)
                Host.Player.Notify("正在结束上次同步，请稍后再试");
            else
                ShowQqFavoriteCheck(provider, qqFavoriteLibrary!, tracks[0]);
            return;
        }
        foreach (var track in tracks)
        {
            qqLikeRevision++;
            qqLikedTracks[track.Mid] = track;
            sync.Toggle(track.Mid);
        }
    }

    private Window? qqFavoriteCheck;

    private void ShowQqFavoriteCheck(QqProvider provider, QqFavoriteLibrary prior, QqTrack track)
    {
        if (qqFavoriteCheck != null) { qqFavoriteCheck.Activate(); return; }
        if (TopLevel.GetTopLevel(Root) is not Window owner || QqProvider.OfficialSongLink(track) is not { } url)
        {
            Host.Player.Notify("无法打开 QQ 歌曲页，请在账号页刷新红心");
            return;
        }
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var dialog = new Window
        {
            Title = "QQ 音乐 · 核对红心", Width = 450, SizeToContent = SizeToContent.Height,
            CanResize = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = body
        };
        body.Children.Add(new TextBlock { Text = $"{track.Title} · {track.Artist}", FontSize = 18,
            FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var liked = prior.Tracks.Contains(track.Mid) ? "已喜欢" : "未喜欢";
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = $"上次核对为「{liked}」。当前无法直接写入，请用同一账号在 QQ 音乐中添加或取消红心，再回来核对。" };
        body.Children.Add(status);
        var buttons = new WrapPanel();
        body.Children.Add(buttons);
        bool Current() => !qqLikesStopping && qqFavoriteCheck == dialog && provider.IsCurrentFavoriteLibrary(prior);
        buttons.Children.Add(GhostButton("打开官方歌曲页", async () =>
        {
            if (!Current()) { dialog.Close(); return; }
            try
            {
                if (!await owner.Launcher.LaunchUriAsync(url))
                    status.Text = "浏览器未能打开，请在 QQ 音乐中手动操作。";
            }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException
                                          or IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            { status.Text = "浏览器未能打开，请在 QQ 音乐中手动操作。"; }
        }));
        buttons.Children.Add(GhostButton("核对云端红心", () =>
        {
            var current = Current();
            dialog.Close();
            if (current) _ = RefreshQqLikesAsync(provider, manual: true, check: (prior, track));
        }));
        buttons.Children.Add(GhostButton("关闭", dialog.Close));
        dialog.Closed += (_, _) => qqFavoriteCheck = null;
        qqFavoriteCheck = dialog;
        _ = dialog.ShowDialog(owner);
    }

    private async Task RefreshQqLikesAsync(QqProvider provider, bool manual = false, QqPlaylistIndex? index = null,
        (QqFavoriteLibrary Prior, QqTrack Track)? check = null)
    {
        if (qqLikesStopping || qqLikesRequest is not null || qqLikesSync?.HasPending == true)
        {
            if (manual) Host.Player.Notify("正在同步，请稍后刷新");
            return;
        }
        using var request = new CancellationTokenSource();
        if (check != null) request.CancelAfter(TimeSpan.FromSeconds(60));
        qqLikesRequest = request;
        var revision = qqLikeRevision;
        try
        {
            var library = check is { } target ? await provider.RecheckFavoriteAsync(target.Prior, target.Track, request.Token)
                : index == null ? await provider.LoadFavoriteLibraryAsync(request.Token)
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
            if (check is { } result)
                Host.Player.Notify(qqLikedMids.Contains(result.Track.Mid) ? "QQ 云端已核对 · 已喜欢" : "QQ 云端已核对 · 未喜欢");
            else if (manual) Host.Player.Notify("已刷新 QQ 音乐红心");
            Program.Log("QQ_LIKED_TRACKS", new { count = qqLikedMids.Count, systemDirectory = library.Playlist.DirectoryId == 201 });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (check != null && !qqLikesStopping && revision == qqLikeRevision)
                Host.Player.Notify("核对超时，保留上次记录");
        }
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
                    stage = failure?.Stage.ToString(), code = failure?.Code,
                    nestedResult = failure?.NestedResultCode,
                    http = (error as HttpRequestException)?.StatusCode is { } status ? (int?)status : null
                });
                if (provider.FavoriteWriteRefusal is long code)
                {
                    Host.Player.Notify($"QQ 未接受红心写入（{code}），再点红心可打开官方歌曲页");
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
                Host.Player.Notify(qqLikeFailures >= 3 ? message + "，再点红心可打开官方歌曲页" : message);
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
        qqFavoriteCheck?.Close();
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
