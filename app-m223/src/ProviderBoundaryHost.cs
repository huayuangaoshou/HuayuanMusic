using HuayuanMusic.Provider.Contracts;

namespace HuayuanPreview;

/// <summary>
/// Controlled in-process read-only provider registry. Prototype only: does not grant
/// filesystem/network permissions or execute untrusted plugins; never stores credentials.
/// No core player/database/audio object is passed to any provider.
/// </summary>
internal sealed class ControlledProviderHost : IDisposable
{
    readonly Dictionary<string, IProviderModule> modules = new(StringComparer.Ordinal);
    readonly object gate = new();
    readonly Dictionary<string, SessionRequests> enabled = new(StringComparer.Ordinal);
    readonly Dictionary<string, ProviderPlaylist[]> metadata = new(StringComparer.Ordinal);
    bool disposed;

    public void Mount(IProviderModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        var id = module.ProviderId;
        if (string.IsNullOrWhiteSpace(id) ||
            !id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
            throw new ArgumentException("Invalid provider identity");
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!modules.TryAdd(id, module))
                throw new InvalidOperationException("Duplicate provider identity");
        }
        // Important: mounting never enables data access or playback.
    }

    public void Enable(string id)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!modules.ContainsKey(id))
                throw new InvalidOperationException("Provider not installed");
            if (!enabled.ContainsKey(id)) enabled.Add(id, new SessionRequests());
        }
    }

    public void Disable(string id)
    {
        lock (gate)
            if (enabled.Remove(id, out var requests)) requests.Invalidate();
    }

    public bool IsEnabled(string id) { lock (gate) return enabled.ContainsKey(id); }

    public async Task<IReadOnlyList<ProviderPlaylist>> ReadAsync(
        string id, string alias, CancellationToken cancellationToken = default)
    {
        IProviderModule module;
        CancellationToken lifetime;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!enabled.TryGetValue(id, out var requests))
                throw new InvalidOperationException("Provider disabled or missing");
            module = modules[id];
            lifetime = requests.Capture();
        }
        if (!module.Capabilities.HasFlag(ProviderCapability.PlaylistRead))
            throw new NotSupportedException("Provider does not declare playlist-read");
        cancellationToken.ThrowIfCancellationRequested();
        var result = await SessionRequests.RunAsync(lifetime, cancellationToken,
            token => module.PlaylistReader.ReadAsync(alias, token));
        cancellationToken.ThrowIfCancellationRequested();
        // Copy and validate all untrusted provider metadata BEFORE publishing it.
        var copies = result.Select(p => new ProviderPlaylist(
            p.ProviderId, p.ProviderPlaylistId, p.Name,
            p.Tracks.Select(t => t with { }).ToArray())).ToArray();
        if (copies.Any(p => p.ProviderId != id || string.IsNullOrWhiteSpace(p.ProviderPlaylistId) ||
            p.Tracks.Any(t => t.ProviderId != id || string.IsNullOrWhiteSpace(t.ProviderTrackId))))
            throw new InvalidDataException("Invalid or cross-provider track identity");
        // Invalidation and publication are atomic even if the old reader ignored cancellation.
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SessionRequests.Demand(lifetime);
            metadata[id + "\u001f" + alias] = copies;
            if (id == "mock-music") metadata[id] = copies;
        }
        return copies;
    }

    public IReadOnlyList<ProviderPlaylist> Snapshot(string id)
    {
        lock (gate) return metadata.TryGetValue(id, out var lists) ? lists : [];
    }

    public IReadOnlyList<ProviderPlaylist> Snapshot(string id,string alias) =>
        Snapshot(id + "\u001f" + alias);

    public void Unmount(string id)
    {
        IProviderModule? module;
        lock (gate)
        {
            Disable(id);
            modules.Remove(id, out module);
        }
        module?.Dispose();
    }

    public void Dispose()
    {
        IProviderModule[] retired;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            foreach (var requests in enabled.Values) requests.Invalidate();
            enabled.Clear();
            retired = modules.Values.ToArray();
            modules.Clear();
        }
        foreach (var module in retired) module.Dispose();
    }
}

internal sealed partial class CorePlaybackAdapter
{
    internal readonly ControlledProviderHost Providers = new();
}
