using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Threading;
using HuayuanMusic.Provider.Qq;
using KugouAvaloniaPlayer.Services;
using KugouAvaloniaPlayer.ViewModels;

namespace HuayuanPreview;

// R40 A2 / R43 C: QQ slot. Guest browsing stays default; a DPAPI credential raises it to signed-in.
internal sealed partial class CorePlaybackAdapter
{
    private QqProvider? qq;
    internal const string QqPrefix = QqProvider.Identity + ":";
    internal event Action<string>? QqNotice;
    internal event Action? QqSessionExpired;
    private CancellationTokenSource? qqLifetime;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> qqLoadFailures = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, QqTrack> qqSources = new(StringComparer.Ordinal);
    private static string QqCredentialPath => Path.Combine(AppDataPaths.LocalRoot, "qq-session.dpapi");

    internal QqProvider GetQq()
    {
        if (qq is not null) return qq;
        var provider = new QqProvider();
        try
        {
            if (File.Exists(QqCredentialPath) && new FileInfo(QqCredentialPath).Length <= 65536)
            {
                var encrypted = File.ReadAllBytes(QqCredentialPath);
                if (DecodeQqLogin(encrypted) is { } session)
                {
                    provider.SetSession(session);
                    qqQueueScope = QueueScope(encrypted);
                }
                else Program.Log("QQ_CREDENTIAL_INVALID_OR_EXPIRED", new { });
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException
                                          or JsonException or NotSupportedException)
        {
            Program.Log("QQ_CREDENTIAL_LOAD_FAILED", new { type = error.GetType().Name });
        }
        provider.SessionExpired += () => Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(qq, provider) || provider.HasSession) return;
            qqQueueScope = null;
            try { File.Delete(QqCredentialPath); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Program.Log("QQ_CREDENTIAL_REMOVE_FAILED", new { type = error.GetType().Name }); }
            QqNotice?.Invoke("QQ 音乐登录已失效，已切回游客模式");
            QqSessionExpired?.Invoke();
        });
        Providers.Mount(provider);
        qqLifetime = new CancellationTokenSource();
        return qq = provider;
    }

    private static QqSession? DecodeQqLogin(byte[] encrypted)
    {
        var plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
        try
        {
            var session = JsonSerializer.Deserialize<QqSession>(plain);
            return QqProvider.IsRestorable(session) ? session : null;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal void StoreQqSession(QqProvider provider, QqSession session)
    {
        if (!ReferenceEquals(provider, qq)) throw new InvalidOperationException("QQ 音乐已停用");
        var previous = qqQueueScope;
        qqQueueScope = null;
        try { qqQueueScope = SaveQqLogin(provider, session, QqCredentialPath); }
        catch { qqQueueScope = previous; throw; }
    }

    private static string SaveQqLogin(QqProvider provider, QqSession session, string path)
    {
        if (!QqProvider.IsRestorable(session)) throw new InvalidDataException("QQ 登录信息已失效");
        var plain = JsonSerializer.SerializeToUtf8Bytes(session);
        try
        {
            var protectedBytes = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var scope = QueueScope(protectedBytes);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(protectedBytes);
                    file.Flush(true);
                }
                if (!provider.TryCommitLogin(session, temporary, path))
                    throw new InvalidDataException("QQ 登录请求已过期");
                return scope;
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { Program.Log("QQ_TEMP_REMOVE_FAILED", new { type = error.GetType().Name }); }
            }
        }
        catch (Exception error) when (error is CryptographicException or UnauthorizedAccessException or IOException)
        {
            throw new IOException("QQ 登录保存失败，未切换账号", error);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal void SignOutQq()
    {
        qq?.SetSession(null);
        qqQueueScope = null;
        if (File.Exists(QqCredentialPath)) File.Delete(QqCredentialPath);
    }

    internal void DisableQq()
    {
        qqSources.Clear();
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
        qqSources.Clear();
        qqLifetime?.Cancel();
        qqLifetime?.Dispose();
        qqLifetime = null;
        foreach (var id in providerTrackKeys.Where(pair => pair.Value.StartsWith(QqPrefix, StringComparison.Ordinal))
                     .Select(pair => pair.Key).ToArray())
            RemoveProviderRegistration(id);
    }

    internal int AdmitQq(QqTrack source, bool publish = true)
    {
        var provider = GetQq();
        qqSources[source.Mid] = source;
        var lifetime = qqLifetime!.Token;
        var key = QqPrefix + source.Mid;
        var scope = QqAdmissionScope ?? throw new InvalidOperationException("登录状态已变化，请重新选择曲目");
        var id = providerTrackKeys.FirstOrDefault(pair => pair.Value == key && CanReuseRegistration(pair.Key, key)).Key;
        if (id != 0) return id;

        var handle = ProviderStreamRegistry.Register(() => !lifetime.IsCancellationRequested && scope == QqAdmissionScope, async ct =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, ct);
            qqLoadFailures.TryRemove(key, out _);
            try
            {
                var (_, stream) = await provider.OpenPlaybackAsync(source.Mid, source.MediaMid, linked.Token)
                    .ConfigureAwait(false);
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
        queueReferences[id] = QueueReference.From(source, scope);
        items.Add(id, new SongItem
        {
            Name = source.Title, Singer = source.Artist, AlbumName = source.Album, Cover = source.Cover,
            DurationSeconds = source.Seconds, LocalFilePath = handle, LocalSourceType = "ProviderStream", Hash = ""
        });
        if (publish) RebuildTrackSnapshot();
        return id;
    }

    internal QqTrack? QqSourceFor(string key) => key.StartsWith(QqPrefix, StringComparison.Ordinal)
        ? qqSources.GetValueOrDefault(key[QqPrefix.Length..])
        : null;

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
