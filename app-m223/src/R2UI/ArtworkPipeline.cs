using HuayuanMusic.Provider.Contracts;
using SkiaSharp;
using Avalonia.Media.Imaging;

namespace HuayuanPreview.R2;

// Per provider and login. Share encoded data, never a disposable UI bitmap.
internal sealed class ArtworkPipeline
{
    internal static readonly SemaphoreSlim Slots = new(4, 4);
    private static readonly SemaphoreSlim DecodeSlots = new(2, 2);
    private const int MaxCachedBytes = 512 * 1024;
    private readonly CancellationToken lifetime;
    private readonly Func<string, CancellationToken, Task<MemoryStream>> open;
    private CatalogReads reads;

    internal ArtworkPipeline(CancellationToken session, Func<string, CancellationToken, Task<MemoryStream>> open)
    {
        lifetime = session;
        this.open = open;
        reads = new(session);
        session.Register(Clear);
    }

    internal bool IsCurrent => !lifetime.IsCancellationRequested;
    internal void Clear() => Interlocked.Exchange(ref reads, new(lifetime));

    private sealed record Cover(byte[] Bytes, bool Portrait);

    internal Task<Bitmap> LoadBitmapAsync(string url, bool thumbnail, int edge, CancellationToken ct) =>
        LoadAsync(url, thumbnail, (stream, portrait) => portrait
            ? Bitmap.DecodeToHeight(stream, edge)
            : Bitmap.DecodeToWidth(stream, edge), ct);

    internal async Task<T> LoadAsync<T>(string url, bool thumbnail, Func<Stream, bool, T> decode,
        CancellationToken ct) where T : class, IDisposable
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        var token = linked.Token;
        var cache = Volatile.Read(ref reads);
        var cover = await cache.ReadAsync("cover", url, 0, token, async active =>
        {
            // Skip transient list rows without delaying a memory hit.
            if (thumbnail) await Task.Delay(65, active).ConfigureAwait(false);
            await Slots.WaitAsync(active).ConfigureAwait(false);
            try
            {
                using var data = await open(url, active).ConfigureAwait(false);
                return await Task.Run(() => Inspect(data), active).ConfigureAwait(false);
            }
            finally { Slots.Release(); }
        }, value => value, value => value.Bytes.Length <= MaxCachedBytes).ConfigureAwait(false);

        await DecodeSlots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var result = await Task.Run(() =>
            {
                using var stream = new MemoryStream(cover.Bytes, writable: false);
                return decode(stream, cover.Portrait);
            }, token).ConfigureAwait(false);
            if (token.IsCancellationRequested)
            {
                result.Dispose();
                token.ThrowIfCancellationRequested();
            }
            return result;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            cache.Forget<Cover>("cover", url, 0, cover);
            throw;
        }
        finally { DecodeSlots.Release(); }
    }

    private static Cover Inspect(MemoryStream data)
    {
        var bytes = data.ToArray();
        using var stream = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width is <= 0 or > 4096 || codec.Info.Height is <= 0 or > 4096)
            throw new InvalidDataException("封面尺寸无效");
        return new(bytes, codec.Info.Height > codec.Info.Width);
    }
}
