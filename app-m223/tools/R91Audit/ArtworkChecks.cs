using HuayuanPreview.R2;
using HuayuanMusic.Provider.Qq;
using HuayuanMusic.Provider.Netease;
using SkiaSharp;

internal static class ArtworkChecks
{
    private static byte[] Image(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.SkyBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static SKBitmap Decode(Stream stream, bool portrait)
    {
        var bitmap = SKBitmap.Decode(stream) ?? throw new InvalidDataException();
        if (portrait != (bitmap.Height > bitmap.Width)) throw new Exception("wrong orientation");
        return bitmap;
    }

    public static async Task Run()
    {
        int count = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            Console.WriteLine($"PASS {++count} {label}");
        }
        async Task Reject<E>(Task task, string label) where E : Exception
        {
            try { await task.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (E) { Check(true, label); return; }
            throw new Exception(label);
        }

        Avalonia.Skia.SkiaPlatform.Initialize();
        var png = Image(32, 64);
        var wide = Image(64, 32);
        var oversized = Image(4097, 2);
        var large = new byte[512 * 1024 + 1];
        png.CopyTo(large, 0);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = new CancellationTokenSource();
        int calls = 0;
        var pipeline = new ArtworkPipeline(session.Token, async (key, ct) =>
        {
            Interlocked.Increment(ref calls);
            await start.Task.WaitAsync(ct);
            return new MemoryStream(key switch
            {
                "bad" => new byte[] { 1, 2, 3 },
                "oversized" => oversized,
                "large" => large,
                "wide" => wide,
                _ => png
            });
        });
        Task<SKBitmap> Read(string key, CancellationToken ct = default, bool thumbnail = false) =>
            pipeline.LoadAsync(key, thumbnail, Decode, ct);
        using var scroll = new CancellationTokenSource();
        var transient = Read("scroll", scroll.Token, true);
        scroll.Cancel();
        await Reject<OperationCanceledException>(transient, "recycled row cancelled");
        Check(calls == 0, "no transient download");
        using var first = new CancellationTokenSource();
        var leader = Read("art", first.Token);
        var readers = Enumerable.Range(0, 24).Select(_ => Read("art")).ToArray();
        first.Cancel();
        await Reject<OperationCanceledException>(leader, "first caller leaves");
        start.SetResult();
        var images = await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(8));
        Check(calls == 1 && images.All(b => b.Height == 64), "one download for 25 overlapping opens");
        Check(images.Distinct().Count() == 24, "each row owns its bitmap");
        foreach (var bitmap in images) bitmap.Dispose();
        using var hit = await Read("art");
        Check(calls == 1 && hit.Width == 32, "cache survives row disposal");
        using var landscape = await Read("wide");
        Check(calls == 2 && landscape.Width == 64, "landscape and portrait distinguished");
        using var tallTile = await pipeline.LoadBitmapAsync("art", true, 32, default);
        using var wideTile = await pipeline.LoadBitmapAsync("wide", true, 32, default);
        Check(tallTile.PixelSize == new Avalonia.PixelSize(16, 32), "Avalonia portrait bounded by height");
        Check(wideTile.PixelSize == new Avalonia.PixelSize(32, 16), "Avalonia landscape bounded by width");
        using var recycled = new CancellationTokenSource();
        SKBitmap? discarded = null;
        await Reject<OperationCanceledException>(pipeline.LoadAsync("art", false, (stream, portrait) =>
        {
            discarded = Decode(stream, portrait);
            recycled.Cancel();
            return discarded;
        }, recycled.Token), "cancel during decode");
        Check(discarded != null && discarded.Handle == IntPtr.Zero, "late bitmap disposed");
        pipeline.Clear();
        using var afterClear = await Read("art");
        Check(calls == 3, "manual clear reloads");
        await Reject<InvalidDataException>(Read("bad"), "corrupt data rejected");
        await Reject<InvalidDataException>(Read("oversized"), "excess dimensions rejected");
        await Reject<InvalidDataException>(pipeline.LoadAsync<SKBitmap>("art", false,
            (_, _) => throw new InvalidDataException(), default), "decode failure evicts");
        using var retry = await Read("art");
        Check(calls == 6, "fresh download after decode failure");
        using var big1 = await Read("large");
        using var big2 = await Read("large");
        Check(calls == 8, "large image not retained");
        session.Cancel();
        Check(!pipeline.IsCurrent, "old session retired");
        await Reject<OperationCanceledException>(Read("art"), "no stale hit");
        Check(calls == 8, "retired session makes no requests");

        using var qq = new QqProvider();
        using var net = new NeteaseProvider();
        var q = new ArtworkPipeline(qq.ArtworkLifetime, qq.OpenArtworkAsync);
        var n = new ArtworkPipeline(net.ArtworkLifetime, net.OpenArtworkAsync);
        await Reject<InvalidDataException>(q.LoadAsync("file:///blocked", false, Decode, default), "QQ address guard");
        await Reject<InvalidDataException>(n.LoadAsync("file:///blocked", false, Decode, default), "Netease address guard");
        qq.SetSession(null);
        Check(!q.IsCurrent && n.IsCurrent, "platform session isolation");
        net.SetSession(null);
        Check(!n.IsCurrent, "Netease signout");

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        var busy = new ArtworkPipeline(default, async (_, ct) =>
        {
            Interlocked.Increment(ref started);
            await gate.Task.WaitAsync(ct);
            return new MemoryStream(png);
        });
        var active = Enumerable.Range(0, 12).Select(i => busy.LoadAsync(i.ToString(), false, Decode, default)).ToArray();
        Check(started == 4 && ArtworkPipeline.Slots.CurrentCount == 0, "four concurrent downloads");
        using var queued = new CancellationTokenSource();
        var waiting = busy.LoadAsync("queued", false, Decode, queued.Token);
        queued.Cancel();
        await Reject<OperationCanceledException>(waiting, "cancel waiting row");
        gate.SetResult();
        foreach (var image in await Task.WhenAll(active).WaitAsync(TimeSpan.FromSeconds(8))) image.Dispose();
        Check(started == 12 && ArtworkPipeline.Slots.CurrentCount == 4, "slots released with no cancelled download");
    }
}
