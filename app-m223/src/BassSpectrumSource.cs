using System.Reflection;
using ManagedBass;
using SimpleAudio;

namespace HuayuanPreview;

internal sealed class BassSpectrumSource(DualTrackAudioPlayer player)
{
    // The active output handle is private in the pinned core. Keep the read-only
    // bridge here so a changed core disables the spectrum without touching playback.
    private static readonly FieldInfo? ActiveDeck = typeof(DualTrackAudioPlayer)
        .GetField("_activeDeck", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly Func<SimpleAudioPlayer, int>? OutputHandle = typeof(SimpleAudioPlayer)
        .GetProperty("Stream", BindingFlags.Instance | BindingFlags.NonPublic)?
        .GetMethod?.CreateDelegate<Func<SimpleAudioPlayer, int>>();

    private readonly float[] bins = new float[DesignTokens.SpectrumFftSize / 2];
    private int previousHandle;
    private int sampleRate;

    internal bool TryRead(out ReadOnlySpan<float> magnitudes, out int frequency, out bool changedChannel)
    {
        magnitudes = default;
        frequency = 0;
        changedChannel = false;
        if (OutputHandle == null || ActiveDeck?.GetValue(player) is not SimpleAudioPlayer deck) return false;
        var handle = OutputHandle(deck);
        if (handle == 0) return false;
        changedChannel = handle != previousHandle;
        if (changedChannel)
        {
            var channel = Bass.ChannelGetInfo(handle);
            if (channel.Frequency <= 0 || (channel.Flags & BassFlags.Decode) != 0) return false;
            previousHandle = handle;
            sampleRate = channel.Frequency;
        }

        if (Bass.ChannelGetData(handle, bins, (int)DataFlags.FFT4096) <= 0)
        {
            previousHandle = 0;
            return false;
        }
        magnitudes = bins;
        frequency = sampleRate;
        return true;
    }
}
