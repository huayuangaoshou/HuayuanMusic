using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Threading;
using HuayuanMusic.Provider.Netease;
using KugouAvaloniaPlayer.Services;
using KugouAvaloniaPlayer.ViewModels;

namespace HuayuanPreview;

internal sealed partial class CorePlaybackAdapter
{
    private NeteaseProvider? netease;
    internal const string NeteasePrefix = NeteaseProvider.Identity + ":";
    internal event Action<string>? NeteaseNotice;
    internal event Action? NeteaseSessionExpired;
    private CancellationTokenSource? neteaseLifetime;
    private static string NeteaseCredentialPath => Path.Combine(AppDataPaths.LocalRoot, "netease-session.dpapi");

    internal NeteaseProvider GetNetease()
    {
        if (netease is not null) return netease;
        var provider = new NeteaseProvider();
        try
        {
            if (File.Exists(NeteaseCredentialPath) && new FileInfo(NeteaseCredentialPath).Length <= 32768)
            {
                var encrypted = File.ReadAllBytes(NeteaseCredentialPath);
                var plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                try
                {
                    provider.SetSession(JsonSerializer.Deserialize<NeteaseSession>(plain));
                    neteaseQueueScope = QueueScope(encrypted);
                }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            Program.Log("NETEASE_CREDENTIAL_LOAD_FAILED", new { type = error.GetType().Name });
        }
        provider.SessionExpired += () => Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(netease, provider) || provider.HasSession) return;
            neteaseQueueScope = null;
            try { File.Delete(NeteaseCredentialPath); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Program.Log("NETEASE_CREDENTIAL_REMOVE_FAILED", new { type = error.GetType().Name }); }
            NeteaseNotice?.Invoke("网易云登录已失效，已切回游客模式");
            NeteaseSessionExpired?.Invoke();
        });
        Providers.Mount(provider);
        neteaseLifetime = new CancellationTokenSource();
        return netease = provider;
    }

    internal void StoreNeteaseSession(NeteaseProvider provider, NeteaseSession session)
    {
        if (!ReferenceEquals(provider, netease)) throw new InvalidOperationException("网易云音乐已停用");
        neteaseQueueScope = null;
        provider.SetSession(session);
        var plain = JsonSerializer.SerializeToUtf8Bytes(session);
        try
        {
            var protectedBytes = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(NeteaseCredentialPath)!);
            var temporary = NeteaseCredentialPath + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, protectedBytes);
                File.Move(temporary, NeteaseCredentialPath, true);
                neteaseQueueScope = QueueScope(protectedBytes);
            }
            finally { File.Delete(temporary); }
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal void SignOutNetease()
    {
        netease?.SetSession(null);
        neteaseQueueScope = null;
        File.Delete(NeteaseCredentialPath);
    }

    internal void DisableNetease()
    {
        if (netease is null) return;
        neteaseLifetime?.Cancel();
        RemoveDesktopProviderEntries(NeteasePrefix);
        Providers.Unmount(NeteaseProvider.Identity);
        neteaseLifetime?.Dispose();
        neteaseLifetime = null;
        netease = null;
        Publish();
    }

    private void ReleaseNeteaseForExit()
    {
        neteaseLifetime?.Cancel();
        neteaseLifetime?.Dispose();
        neteaseLifetime = null;
        foreach (var id in providerTrackKeys.Where(pair => pair.Value.StartsWith(NeteasePrefix, StringComparison.Ordinal))
                     .Select(pair => pair.Key).ToArray())
            RemoveProviderRegistration(id);
    }

    internal int AdmitNetease(NeteaseTrack source, bool publish = true)
    {
        var provider = GetNetease();
        var lifetime = neteaseLifetime!.Token;
        var key = NeteasePrefix + source.Id.ToString(CultureInfo.InvariantCulture);
        var scope = NeteaseAdmissionScope ?? throw new InvalidOperationException("登录状态已变化，请重新选择曲目");
        var id = providerTrackKeys.FirstOrDefault(pair => pair.Value == key && CanReuseRegistration(pair.Key, key)).Key;
        if (id == 0)
        {
            var handle = ProviderStreamRegistry.Register(() => !lifetime.IsCancellationRequested && scope == NeteaseAdmissionScope, async ct =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, ct);
                neteaseLoadFailures.TryRemove(key, out _);
                (NeteaseMedia media, MemoryStream stream, string level) opened;
                try { opened = await provider.OpenPlaybackAsync(source.Id, R2.DesktopPreferences.Quality, linked.Token); }
                catch (NeteasePlaybackException error) when (!linked.IsCancellationRequested)
                {
                    neteaseLoadFailures[key] = error.Message;
                    throw;
                }
                var (media, stream, level) = opened;
                Program.Log("NETEASE_MEDIA_LEVEL", new { level });
                try
                {
                    if (media.PreviewStart is int start && media.PreviewEnd is int end)
                    {
                        var seconds = end - start;
                        var length = new ATL.Track(stream, "").DurationMs;
                        stream.Position = 0;
                        if (seconds <= 0 || length <= 0 || length > seconds * 1000L + 1000)
                            throw new InvalidDataException("无法确认试听片段范围");
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!lifetime.IsCancellationRequested && !ct.IsCancellationRequested)
                                NeteaseNotice?.Invoke($"试听片段 · {seconds} 秒");
                        });
                    }
                    return new ProviderStreamRegistry.Input(stream, stream.Length, stream);
                }
                catch { stream.Dispose(); throw; }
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
        }
        return id;
    }

    internal Task PlayNeteaseAsync(NeteaseTrack source) => Run("Play", async () =>
    {
        var id = AdmitNetease(source);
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
            if (!root.Player.IsPlayingAudio) throw new IOException("音频未开始");
        }
        finally
        {
            PruneUnusedProviderTracks();
            RebuildTrackSnapshot();
        }
    });

    private void RemoveDesktopProviderEntries(string prefix)
    {
        var ids = providerTrackKeys.Where(pair => pair.Value.StartsWith(prefix, StringComparison.Ordinal))
            .Select(pair => pair.Key).ToArray();
        var handles = ids.Select(id => items[id].LocalFilePath).ToHashSet();
        foreach (var item in root.Player.OriginalControlledQueue.Where(song => handles.Contains(song.LocalFilePath))
            .OrderByDescending(song => Equals(root.Player.CurrentPlayingSong, song)).ToArray())
        {
            if (Equals(root.Player.CurrentPlayingSong, item))
            {
                root.Player.StopControlledPlayback();
                root.Player.SelectQueueSongWithoutAudio(null);
            }
            root.Player.RemoveFromQueueCommand.Execute(item);
        }
        foreach (var id in ids) RemoveProviderRegistration(id);
        RebuildTrackSnapshot();
    }

    private void RemoveProviderRegistration(int id)
    {
        if (items.Remove(id, out var song) && song.LocalFilePath is { } path && providerSources.Remove(path))
            ProviderStreamRegistry.Remove(path);
        queueReferences.Remove(id);
        providerTrackKeys.Remove(id);
        providerArtworkAccounts.Remove(id);
        providerMetadata.Remove(id);
        deferredDesktopIds.Remove(id);
    }
}
