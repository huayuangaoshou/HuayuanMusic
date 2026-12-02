using HuayuanMusic.Provider.Qq;
using KugouAvaloniaPlayer.Services;
using KugouAvaloniaPlayer.ViewModels;

namespace HuayuanPreview;

// R40 A2: QQ slot. Guest mode only - no credentials, no login surface, one admission funnel like Netease.
internal sealed partial class CorePlaybackAdapter
{
    private QqProvider? qq;
    internal const string QqPrefix = QqProvider.Identity + ":";
    private CancellationTokenSource? qqLifetime;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> qqLoadFailures = new();

    internal QqProvider GetQq()
    {
        if (qq is not null) return qq;
        var provider = new QqProvider();
        Providers.Mount(provider);
        qqLifetime = new CancellationTokenSource();
        return qq = provider;
    }

    internal void DisableQq()
    {
        if (qq is null) return;
        qqLifetime?.Cancel();
        RemoveDesktopProviderEntries(QqPrefix);
        Providers.Unmount(QqProvider.Identity);
        qqLifetime?.Dispose();
        qqLifetime = null;
        qq = null;
        Publish();
    }

    private void ReleaseQqForExit()
    {
        qqLifetime?.Cancel();
        qqLifetime?.Dispose();
        qqLifetime = null;
        foreach (var id in providerTrackKeys.Where(pair => pair.Value.StartsWith(QqPrefix, StringComparison.Ordinal))
                     .Select(pair => pair.Key).ToArray())
            RemoveProviderRegistration(id);
    }

    internal int AdmitQq(QqTrack source)
    {
        var provider = GetQq();
        var lifetime = qqLifetime!.Token;
        var key = QqPrefix + source.Mid;
        var id = providerTrackKeys.FirstOrDefault(pair => pair.Value == key).Key;
        if (id != 0) return id;

        var handle = ProviderStreamRegistry.Register(() => !lifetime.IsCancellationRequested, async ct =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, ct);
            qqLoadFailures.TryRemove(key, out _);
            try
            {
                var (_, stream) = await provider.OpenPlaybackAsync(source.Mid, linked.Token).ConfigureAwait(false);
                return new ProviderStreamRegistry.Input(stream, stream.Length, stream);
            }
            catch (QqPlaybackException error) when (!linked.IsCancellationRequested)
            {
                qqLoadFailures[key] = error.Message;
                throw;
            }
        }, "", allowPreparation: false, desktopCatalog: true);
        providerSources.Add(handle);
        id = ++providerId;
        providerTrackKeys.Add(id, key);
        items.Add(id, new SongItem
        {
            Name = source.Title, Singer = source.Artist, AlbumName = source.Album, Cover = source.Cover,
            DurationSeconds = source.Seconds, LocalFilePath = handle, LocalSourceType = "ProviderStream", Hash = ""
        });
        RebuildTrackSnapshot();
        return id;
    }

    internal Task PlayQqAsync(QqTrack source) => Run("Play", async () =>
    {
        var id = AdmitQq(source);
        var song = Song(id);
        var existing = root.Player.PlaybackQueue.FirstOrDefault(row => row.LocalFilePath == song.LocalFilePath);
        try
        {
            if (existing is null)
            {
                if (root.Player.CurrentPlayingSong is { } current && root.Player.PlaybackQueue.Contains(current))
                    root.Player.PrioritizeControlledQueueEntry(song.NewQueueEntry());
                else
                    commands.AddToQueue([song]);
                existing = root.Player.PlaybackQueue.First(row => row.LocalFilePath == song.LocalFilePath);
            }
            await WithTrackFadeAsync(() => root.Player.PlayControlledQueueEntryAsync(existing));
            if (!root.Player.IsPlayingAudio || root.Player.CurrentPlayingSong?.QueueEntryId != existing.QueueEntryId)
                throw new IOException("音频未开始");
            Program.Log("QQ_PLAY", new { playing = true });
        }
        catch (Exception error)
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
}
