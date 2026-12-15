using KugouAvaloniaPlayer.Services;

namespace HuayuanPreview;

internal sealed partial class CorePlaybackAdapter
{
    private void ClearProviderFailures(string prefix)
    {
        foreach (var key in unavailable.Keys.Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray())
            unavailable.Remove(key);
        if (prefix == QqPrefix) qqLoadFailures.Clear();
        if (prefix == NeteasePrefix) neteaseLoadFailures.Clear();
    }

    // Scope removal by provider and exact stream handle. Exit keeps the persisted queue intact.
    private void ReleaseProviderEntries(string prefix, bool removeQueue)
    {
        var ids = providerTrackKeys.Where(pair => pair.Value.StartsWith(prefix, StringComparison.Ordinal))
            .Select(pair => pair.Key).ToArray();
        if (removeQueue && ids.Length != 0)
        {
            var handles = ids.Select(id => items[id].LocalFilePath).OfType<string>().ToHashSet(StringComparer.Ordinal);
            root.Player.RemoveControlledProviderEntries(handles);
        }
        foreach (var id in ids) RemoveProviderRegistration(id);
        ClearProviderFailures(prefix);
        if (removeQueue) RebuildTrackSnapshot();
    }

    private void PruneUnusedProviderTracks()
    {
        var retained = root.Player.PlaybackQueue.Select(song => song.LocalFilePath)
            .Append(root.Player.CurrentPlayingSong?.LocalFilePath).ToHashSet();
        foreach (var pair in items.Where(pair => pair.Value.LocalSourceType == "ProviderStream" &&
                     !retained.Contains(pair.Value.LocalFilePath)).ToArray())
            RemoveProviderRegistration(pair.Key);
    }

    private void RemoveProviderRegistration(int id)
    {
        if (items.Remove(id, out var song) && song.LocalFilePath is { } path && providerSources.Remove(path))
            ProviderStreamRegistry.Remove(path);
        idsByPath = null;
        queueReferences.Remove(id);
        providerTrackKeys.Remove(id);
        providerArtworkAccounts.Remove(id);
        providerMetadata.Remove(id);
        deferredDesktopIds.Remove(id);
    }
}
