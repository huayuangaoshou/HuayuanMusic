using HuayuanPreview.R2;

namespace HuayuanPreview;

internal sealed partial class CorePlaybackAdapter
{
    private ArtworkPipeline? qqArtwork, neteaseArtwork;

    internal ArtworkPipeline GetArtworkPipeline(bool isQq)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (isQq)
        {
            if (qqArtwork is { IsCurrent: true }) return qqArtwork;
            var provider = GetQq();
            return qqArtwork = new(provider.ArtworkLifetime, provider.OpenArtworkAsync);
        }
        if (neteaseArtwork is { IsCurrent: true }) return neteaseArtwork;
        var net = GetNetease();
        return neteaseArtwork = new(net.ArtworkLifetime, net.OpenArtworkAsync);
    }

    internal void ClearArtworkMemory()
    {
        qqArtwork?.Clear();
        neteaseArtwork?.Clear();
    }
}
