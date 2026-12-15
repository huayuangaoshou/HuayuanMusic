using System.Diagnostics;
using System.Text.Json;
using HuayuanMusic.Provider.Kugou;
using HuayuanPreview.R2;
using KugouAvaloniaPlayer.Models;
using KugouAvaloniaPlayer.Services;
using KugouAvaloniaPlayer.ViewModels;

namespace HuayuanPreview;

internal sealed partial class CorePlaybackAdapter
{
    private volatile string? qqQueueScope, neteaseQueueScope;
    private string? QqAdmissionScope => qq == null ? null : qq.HasSession ? qqQueueScope : GuestScope;
    private string? NeteaseAdmissionScope => netease == null ? null : netease.HasSession ? neteaseQueueScope : GuestScope;

    // Saved guest metadata can be restored after login. A live handle belongs to one scope only.
    internal bool CanReuseRegistration(int id, string key)
    {
        if (key.StartsWith(QqPrefix, StringComparison.Ordinal))
            return queueReferences.TryGetValue(id, out var q) && q.Qq != null &&
                q.Scope != null && q.Scope == QqAdmissionScope;
        if (key.StartsWith(NeteasePrefix, StringComparison.Ordinal))
            return queueReferences.TryGetValue(id, out var n) && n.Netease != null &&
                n.Scope != null && n.Scope == NeteaseAdmissionScope;
        return true;
    }
    private readonly Dictionary<int,QueueReference> queueReferences = new();
    private static readonly string DesktopQueuePath = Path.Combine(AppDataPaths.RoamingRoot, "desktop-queue.json");
    private Task queueWrite = Task.CompletedTask;
    private CoreQueueEntry[] lastSavedEntries = [];
    private Guid lastSavedSelection;
    private int lastSavedMode;
    private bool lastSavedPlaying;
    private bool lastSavedPaused;
    private double lastSavedPosition;
    private long lastQueueWriteTimestamp;
    private (Guid Entry, double Position)? desktopResume;
    private readonly HashSet<int> deferredDesktopIds = [];
    internal int StartupPendingQueueCount => deferredDesktopIds.Count;
    private Func<bool>? restoredSession;
    private Task catalogReady = Task.CompletedTask;
    private string? restoredAccount;
    private bool restoringDesktopConnection;
    internal bool DesktopQueueTracking { get; set; }

    internal async Task RestoreDesktopQueueAsync(P2AWorkspace concept)
    {
        if (!DesktopPreferences.Behavior.RestoreQueue || !File.Exists(DesktopQueuePath)) return;
        var elapsed = Stopwatch.StartNew();
        var initialSelection = root.Player.CurrentPlayingSong;
        var initialQueue = root.Player.PlaybackQueue.ToArray();
        var saved = await Task.Run(() =>
        {
            try
            {
                if (new FileInfo(DesktopQueuePath).Length > 8 * 1024 * 1024) return null;
                return SavedQueue.Read(File.ReadAllText(DesktopQueuePath));
            }
            catch (Exception error) when(error is IOException or UnauthorizedAccessException or JsonException)
            { Program.Log("DESKTOP_QUEUE_READ_FAILED",new { type=error.GetType().Name }); return null; }
        });
        if (saved == null) return;
        if (disposed != 0 || !root.Coordinator.Player.IsStopped ||
            !ReferenceEquals(initialSelection, root.Player.CurrentPlayingSong) ||
            !initialQueue.SequenceEqual(root.Player.PlaybackQueue)) return;
        restoredAccount = DesktopPreferences.Behavior.Kugou == DesktopDlcState.Enabled &&
            (!concept.Connected || concept.AccountKey == saved.Account) ? saved.Account : null;
        var entries = new Dictionary<Guid, SongItem>();
        var admitted = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in saved.Entries)
        {
            int id = entry.LocalTrack;
            if (entry.Reference is { } reference)
            {
                if (RestoreQueueReference(reference) is not int restoredId) continue;
                id = restoredId;
            }
            else if (entry.Online is { } track)
            {
                if (string.IsNullOrEmpty(restoredAccount) || track.Id is not { Length: 32 } ||
                    !track.Id.All(Uri.IsHexDigit) || string.IsNullOrWhiteSpace(track.Title)) continue;
                if (!admitted.TryGetValue(track.Id, out id))
                {
                    id = AdmitLazyDesktopSong(track, "standard", () => restoredSession?.Invoke() == true &&
                        Kugou.CatalogTrackForPlaylist(track.Id) != null, CancellationToken.None,
                        publish: false, account: restoredAccount);
                    admitted.Add(track.Id, id);
                    deferredDesktopIds.Add(id);
                }
            }
            if (!items.TryGetValue(id, out var item) ||
                (entry.Online == null && entry.Reference == null && item.LocalSourceType != "LocalFile")) continue;
            var song = item.NewQueueEntry();
            song.QueueEntryId = entry.Entry;
            entries.Add(entry.Entry, song);
        }
        var (visible, original) = saved.Order(entries);
        RebuildTrackSnapshot();
        desktopResume = null;
        var selection = SelectSurvivor(saved.Selected, saved.Entries.Select(e => e.Entry), entries.ContainsKey);
        root.Player.RestoreDesktopQueue(visible, original, selection, saved.Mode);
        var resume = saved.ResumePosition(root.Player.CurrentPlayingSong?.QueueEntryId);
        if (resume > 0) await SeekAsync(resume);
        Publish();
        Program.Log("DESKTOP_QUEUE_RESTORED", new
        {
            count = visible.Length, online = visible.Count(song => song.LocalSourceType == "ProviderStream"), playing = State.Playing,
            position = State.Position, wasPlaying = saved.WasPlaying, elapsedMs = elapsed.Elapsed.TotalMilliseconds
        });
    }

    internal async Task RestoreDesktopConnectionAndCatalogAsync(P2AWorkspace concept, Task connection, CancellationToken ct)
    {
        var completion = catalogReady = CompleteAsync();
        await completion;

        async Task CompleteAsync()
        {
            await connection;
            if (ct.IsCancellationRequested || disposed != 0 || deferredDesktopIds.Count == 0 || !concept.Connected ||
                concept.AccountKey != restoredAccount) return;

            var generation = Kugou.Generation;
            var provider = Kugou;
            bool SessionCurrent() => ReferenceEquals(provider, Kugou) && provider.Generation == generation &&
                provider.Enabled && provider.LoggedIn && provider.DirectAccountCacheKey == restoredAccount;
            var catalog = deferredDesktopIds.Select(id => providerMetadata[id]).ToArray();
            try
            {
                var catalogStarted = Program.StartupElapsedMs;
                await concept.DesktopCall(async (gateway, ct) =>
                {
                    await gateway.RestoreDesktopCatalogAsync(catalog, ct);
                    return true;
                }, ct);
                Program.StartupSpan("kugou_queue_catalog_register", catalogStarted);
                if (ct.IsCancellationRequested || disposed != 0 || !SessionCurrent() || deferredDesktopIds.Count == 0) return;
                restoredSession = SessionCurrent;
                Program.StartupMark("catalog_ready", measures: new { count = catalog.Length });
                deferredDesktopIds.Clear();
                Program.StartupMark("queue_play_gate_open", measures: new { source = "catalog" });
                concept.NotifyRestoredDesktopCatalog();
                Publish();
                Program.Log("DESKTOP_QUEUE_CATALOG_READY", new { count = catalog.Length });
            }
            catch (Exception error)
            {
                Program.Log("DESKTOP_QUEUE_CATALOG_DEFERRED", new { type = error.GetType().Name });
            }
        }
    }

    internal async Task AttachStartupConnectionAsync(P2AWorkspace concept,
        Task<P2AWorkspace.PreparedConnection?> preparation, CancellationToken ct)
    {
        restoringDesktopConnection = true;
        try { await concept.AttachStartupConnectionAsync(preparation, ct); }
        finally { restoringDesktopConnection = false; }
    }

    private bool DesktopQueueEntryIsPending(SongItem song) =>
        deferredDesktopIds.Count > 0 && ProviderStreamRegistry.IsProvider(song.LocalFilePath) &&
        deferredDesktopIds.Contains(Id(song));

    // An explicit play can join the queue registration without waiting for playlist sync.
    private async Task WaitForDesktopQueueEntryAsync(SongItem song)
    {
        if (!DesktopQueueEntryIsPending(song)) return;
        var ready = catalogReady;
        if (DesktopPreferences.Behavior.Kugou == DesktopDlcState.Enabled && !ready.IsCompleted)
        {
            try { await ready.WaitAsync(TimeSpan.FromSeconds(8)); }
            catch (TimeoutException) { }
        }
        if (DesktopQueueEntryIsPending(song) || !ProviderStreamRegistry.Allows(song.LocalFilePath))
            throw new InvalidOperationException("在线曲目暂不可用");
    }

    internal void StartDesktopQueueTracking()
    {
        if (DesktopQueueTracking) return;
        DesktopQueueTracking = true;
        RememberQueueSnapshot(State);
        Changed += TrackDesktopQueue;
    }

    private void TrackDesktopQueue(PlaybackSnapshot snapshot)
    {
        if (!DesktopQueueTracking) return;
        if (desktopResume is { } pending && pending.Entry != snapshot.CurrentEntryId)
            desktopResume = null;
        bool queueChanged = snapshot.CurrentEntryId != lastSavedSelection || snapshot.Mode != lastSavedMode ||
            (!ReferenceEquals(snapshot.QueueEntries,lastSavedEntries) && !snapshot.QueueEntries.SequenceEqual(lastSavedEntries));
        bool transportChanged = snapshot.Playing != lastSavedPlaying || snapshot.Paused != lastSavedPaused;
        bool positionChanged = Math.Abs(snapshot.Position - lastSavedPosition) >= .05;
        if (queueChanged || transportChanged || positionChanged &&
            (!snapshot.Playing || Stopwatch.GetElapsedTime(lastQueueWriteTimestamp) >= TimeSpan.FromSeconds(30)))
        {
            RememberQueueSnapshot(snapshot);
            _ = SaveDesktopQueueAsync();
        }
    }

    private void RememberQueueSnapshot(PlaybackSnapshot snapshot)
    {
        lastSavedEntries = snapshot.QueueEntries;
        lastSavedSelection = snapshot.CurrentEntryId;
        lastSavedMode = snapshot.Mode;
        lastSavedPlaying = snapshot.Playing;
        lastSavedPaused = snapshot.Paused;
        lastSavedPosition = snapshot.Position;
        lastQueueWriteTimestamp = Stopwatch.GetTimestamp();
    }

    private void ApplyDesktopResumePosition(SongItem song)
    {
        var requested = desktopResume;
        desktopResume = null;
        if (requested is not { } pending || pending.Entry != song.QueueEntryId || pending.Position <= 0)
            return;
        try
        {
            var player = root.Coordinator.Player;
            var length = player.GetDuration().TotalSeconds;
            var position = length > 0 ? Math.Clamp(pending.Position, 0, Math.Max(0, length - .25)) : pending.Position;
            player.SetPosition(TimeSpan.FromSeconds(position));
            root.Player.CurrentPositionSeconds = player.GetPosition().TotalSeconds;
            Program.Log("DESKTOP_QUEUE_RESUMED", new { requested = position, actual = root.Player.CurrentPositionSeconds });
        }
        catch (Exception error) { Program.Log("DESKTOP_QUEUE_RESUME_FAILED", new { type = error.GetType().Name }); }
    }

    private int? RestoreQueueReference(QueueReference reference)
    {
        if (!reference.Valid()) return null;
        if (reference.Qq is { } q && reference.Matches(GetQq().HasSession, qqQueueScope))
            return AdmitQq(q, publish: false);
        if (reference.Netease is { } n && reference.Matches(GetNetease().HasSession, neteaseQueueScope))
            return AdmitNetease(n, publish: false);
        return null;
    }

    private SavedEntry? CaptureReference(CoreQueueEntry entry, QueueReference reference)
    {
        var matches = reference.Qq != null
            ? reference.Matches(qq?.HasSession == true, qqQueueScope)
            : reference.Matches(netease?.HasSession == true, neteaseQueueScope);
        return matches && reference.Valid() ? new(entry.EntryId, 0, null, reference) : null;
    }

    internal Task SaveDesktopQueueAsync()
    {
        var account = Kugou.DirectAccountCacheKey ?? restoredAccount;
        CatalogTrack? OnlineMetadata(int id) => providerTrackKeys.TryGetValue(id, out var key) &&
            key.StartsWith($"kugou-concept:{account}:", StringComparison.Ordinal)
                ? providerMetadata.GetValueOrDefault(id) : null;
        SavedEntry? Capture(CoreQueueEntry entry)
        {
            if (queueReferences.TryGetValue(entry.TrackId, out var reference))
            {
                return CaptureReference(entry, reference);
            }
            if (OnlineMetadata(entry.TrackId) is { } online)
                return new(entry.EntryId, 0, online with { Cover = null });
            return items.TryGetValue(entry.TrackId, out var local) && local.LocalSourceType == "LocalFile"
                ? new(entry.EntryId, entry.TrackId, null) : null;
        }
        var player = root.Coordinator.Player;
        double position = player.IsStopped ? State.Position : player.GetPosition().TotalSeconds;
        if (State.CurrentEntryId == Guid.Empty || !double.IsFinite(position) || position < 0) position = 0;
        SavedQueue snapshot;
        using (new R2.ListEventMeter("queuePersistSnapshot", State.QueueEntries.Length))
        {
            var captured = State.QueueEntries.Select(Capture).OfType<SavedEntry>().ToArray();
            snapshot = SavedQueue.Capture(account, State.CurrentEntryId, (PlayMode)State.Mode, captured,
                root.Player.OriginalControlledQueue.Select(song => song.QueueEntryId).ToArray(),
                position, player.IsPlaying, State.QueueEntries.Select(entry => entry.EntryId));
        }
        return queueWrite = PersistAsync(queueWrite,snapshot);
    }

    private static async Task PersistAsync(Task prior, SavedQueue snapshot)
    {
        await prior;
        try
        {
            await Task.Run(() =>
            {
                using var timing = new R2.ListEventMeter("queuePersistWrite", snapshot.Entries.Length);
                Directory.CreateDirectory(Path.GetDirectoryName(DesktopQueuePath)!);
                var payload = JsonSerializer.SerializeToUtf8Bytes(snapshot);
                if (payload.Length > 8 * 1024 * 1024) throw new IOException("队列超出恢复容量");
                File.WriteAllBytes(DesktopQueuePath+".tmp",payload);
                File.Move(DesktopQueuePath+".tmp",DesktopQueuePath,true);
            });
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        { Program.Log("DESKTOP_QUEUE_WRITE_FAILED",new { type=error.GetType().Name }); }
    }
}
