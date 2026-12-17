using KugouAvaloniaPlayer.Services;
using HuayuanPreview.R2;

namespace HuayuanPreview;

internal sealed partial class CorePlaybackAdapter
{
    // Check identity and entitlement before any list-order or registration cache hit.
    internal void ValidateDesktopTrack(TrackRow row, P2AWorkspace concept)
    {
        if (row.HasStaleRegistration) throw new InvalidOperationException(TrackRow.StaleRegistrationMessage);
        if (row.IsLocalTrack) return;
        if (row.IsQqTrack)
        {
            if (row.NeedsQqVip) throw new UnauthorizedAccessException(TrackRow.QqVipMessage);
            if (row.QqSource is { } source
                ? !string.IsNullOrWhiteSpace(source.Mid) && QqPrefix + source.Mid == row.Track.Key
                : providerTrackKeys.GetValueOrDefault(row.Track.Id) == row.CatalogIdentity &&
                  CanReuseRegistration(row.Track.Id, row.CatalogIdentity))
                return;
            throw new InvalidOperationException("请重新选择 QQ 音乐曲目");
        }
        if (row.IsNeteaseTrack)
        {
            if (row.NeteaseId <= 0) throw new InvalidOperationException("网易云曲目编号无效");
            return;
        }
        if (!row.IsKugouTrack) throw new InvalidOperationException("无法识别歌曲来源");
        if (!concept.M223CanQueue(row.Track.Key)) throw new UnauthorizedAccessException("当前会话未授权这首平台曲目");
    }

    // Route catalog selections here. Explicit queue selections retain their QueueEntryId.
    internal async Task<int> AdmitDesktopTrackAsync(TrackRow row, P2AWorkspace concept, bool publish = true,
        Dictionary<string,int>? known = null)
    {
        ValidateDesktopTrack(row, concept);
        if (row.IsLocalTrack) return row.Track.Id;

        var key = row.CatalogIdentity;
        if (known != null && known.TryGetValue(key, out var cached) && CanReuseRegistration(cached, key))
            return cached;

        int id;
        if (row.IsQqTrack)
            id = row.QqSource is { } source ? AdmitQq(source, publish) : row.Track.Id;
        else if (row.IsNeteaseTrack)
        {
            id = AdmitNetease(new(row.NeteaseId, row.Name, row.Singer, row.AlbumName, (int)row.Track.Duration, row.Track.Cover), publish);
        }
        else if (row.IsKugouTrack)
            id = await concept.M223AdmitAsync(row.Track.Key, publish);
        else
            throw new InvalidOperationException("无法识别歌曲来源");

        if (known != null) known[key] = id;
        return id;
    }

    internal Task PlayCatalogTrackAsync(TrackRow row, P2AWorkspace concept) => Run("Play", async () =>
    {
        try
        {
            var id = await AdmitDesktopTrackAsync(row, concept);
            var song = Song(id);
            var existing = root.Player.PlaybackQueue.FirstOrDefault(item => item.LocalFilePath == song.LocalFilePath);
            if (existing is null)
            {
                if (root.Player.CurrentPlayingSong is { } current && root.Player.PlaybackQueue.Contains(current))
                    root.Player.PrioritizeControlledQueueEntry(song.NewQueueEntry());
                else
                    commands.AddToQueue([song]);
                existing = root.Player.PlaybackQueue.First(item => item.LocalFilePath == song.LocalFilePath);
            }
            SetOrigin(existing,row);
            await WithTrackFadeAsync(() => root.Player.PlayControlledQueueEntryAsync(existing));
            if (!root.Player.IsPlayingAudio || root.Player.CurrentPlayingSong?.QueueEntryId != existing.QueueEntryId)
                throw new IOException("音频未开始");
            if (row.IsQqTrack) Program.Log("QQ_PLAY", new { playing = true });
        }
        catch (Exception error) when (row.IsQqTrack)
        {
            Program.Log("QQ_PLAY_FAILED", new { stage = "play", type = error.GetType().Name });
            throw;
        }
        finally
        {
            PruneUnusedProviderTracks();
            RebuildTrackSnapshot();
        }
    });

    internal Task PlayDesktopListAsync(TrackRow[] rows, int start, P2AWorkspace concept) => Run("DesktopList", async () =>
    {
        if (rows.Length == 0 || start < 0 || start >= rows.Length) throw new InvalidOperationException("歌曲列表已变化");
        if (rows.Length > PlaybackQueueManager.MaxQueueSize) throw new InvalidOperationException("歌曲列表超过队列容量");
        foreach (var row in rows) ValidateDesktopTrack(row, concept);
        var reusable = providerTrackKeys.Where(pair => CanReuseRegistration(pair.Key, pair.Value)).ToArray();
        var providerBySource = reusable.ToDictionary(entry => items[entry.Key].LocalFilePath!, entry => entry.Value);
        string ExistingKey(KugouAvaloniaPlayer.ViewModels.SongItem song) =>
            song.LocalFilePath is { } path && providerBySource.TryGetValue(path, out var key) ? key : "local:" + song.LocalTrackId;
        var original = root.Player.OriginalControlledQueue;
        if (original.Count == rows.Length && SameQueueOrder(original.Select(ExistingKey), rows.Select(row => row.CatalogIdentity)))
        {
            for(int i=0;i<rows.Length;i++) SetOrigin(original[i],rows[i]);
            await WithTrackFadeAsync(() => root.Player.PlayControlledQueueEntryAsync(original[start]));
        }
        else
        {
            var known = reusable.GroupBy(entry => entry.Value).ToDictionary(group => group.Key, group => group.First().Key);
            try
            {
                var entries = new KugouAvaloniaPlayer.ViewModels.SongItem[rows.Length];
                for (int i = 0; i < rows.Length; i++)
                {
                    var id = await AdmitDesktopTrackAsync(rows[i], concept, publish: false, known: known);
                    entries[i] = Song(id).NewQueueEntry();
                    SetOrigin(entries[i],rows[i]);
                }
                RebuildTrackSnapshot();
                await WithTrackFadeAsync(() => root.Player.PlaySongAsync(entries[start], entries));
            }
            finally
            {
                PruneUnusedProviderTracks();
                RebuildTrackSnapshot();
            }
        }
        if (!root.Player.IsPlayingAudio) throw new IOException("音频未开始");
        if (PersistQueue) root.Player.FlushControlledQueue();
        await root.ViewModel.History.LoadAsync();
        RefreshRecords();
    });
}
