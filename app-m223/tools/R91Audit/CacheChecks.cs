using HuayuanMusic.Provider.Contracts;
using HuayuanMusic.Provider.Netease;
using HuayuanMusic.Provider.Qq;

internal static partial class PagingChecks
{
    private sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    public static async Task CheckCache()
    {
        int count = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new Exception(name);
            Console.WriteLine($"PASS {++count} {name}");
        }
        async Task Reject<E>(Task task, string name) where E : Exception
        {
            try { await task.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (E) { Check(true, name); return; }
            throw new Exception(name);
        }

        var clock = new Clock();
        var cache = new CatalogReads(default, clock);
        int calls = 0;
        Task<string> Get(string id = "x", string op = "album", int offset = 0) =>
            cache.ReadAsync(op, id, offset, default, _ => Task.FromResult((++calls).ToString()), x => x, _ => true);
        var first = await Get();
        clock.Seconds = 59;
        Check(await Get() == first && calls == 1, "hit within TTL");
        clock.Seconds++;
        Check(await Get() != first && calls == 2, "absolute expiry at 60 seconds");
        await Get("X");
        await Get(op: "artist");
        await Get(offset: 30);
        Check(calls == 5, "case, operation and offset independent");
        for (int i = 0; i < 32; i++) { clock.Seconds++; await Get(i.ToString()); }
        await Get("31");
        Check(calls == 37, "newest retained");
        await Get();
        Check(calls == 38, "capacity enforced");

        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken shared = default;
        int starts = 0;
        Task<string> Join(CancellationToken ct) => cache.ReadAsync("playlist", "x", 0, ct, t =>
        {
            starts++;
            shared = t;
            return release.Task;
        }, x => x);
        using var caller = new CancellationTokenSource();
        var leader = Join(caller.Token);
        var follower = Join(default);
        Check(starts == 1, "two concurrent readers share one request");
        caller.Cancel();
        await Reject<OperationCanceledException>(leader, "caller can leave");
        Check(!shared.IsCancellationRequested, "remaining reader keeps request");
        release.SetResult("ok");
        Check(await follower == "ok", "remaining reader receives value");
        await Join(default);
        Check(starts == 2, "playlist result not retained");

        var late = new TaskCompletionSource<string>();
        using var last = new CancellationTokenSource();
        var orphan = cache.ReadAsync("artist", "late", 0, last.Token, t =>
        {
            shared = t;
            return late.Task;
        }, x => x, _ => true);
        last.Cancel();
        await Reject<OperationCanceledException>(orphan, "last caller leaves");
        Check(shared.IsCancellationRequested, "underlying read cancelled");
        var fresh = await Get("late", "artist");
        late.SetResult("stale");
        Check(await Get("late", "artist") == fresh, "late response cannot replace retry");

        var scope = new SessionRequests();
        var previous = scope.Catalog;
        var slow = new TaskCompletionSource<string>();
        var stale = previous.ReadAsync("album", "1", 0, default, _ => slow.Task, x => x, _ => true);
        scope.Invalidate();
        await Reject<UnauthorizedAccessException>(stale, "logout interrupts uncooperative read");
        slow.SetResult("old");
        await Reject<UnauthorizedAccessException>(previous.ReadAsync("album", "1", 0, default,
            _ => Task.FromResult("old"), x => x), "retired reader cannot restart");
        Check(await scope.Catalog.ReadAsync("album", "1", 0, default,
            _ => Task.FromResult("new"), x => x, _ => true) == "new", "new session isolated");

        using var net = new NeteaseProvider();
        var wire = Install(net, n => new { code = 200, album = new { id = n == 1 ? 99 : 7, name = "album" },
            songs = new[] { new { id = n, name = "song" } } });
        await Reject<InvalidDataException>(net.AlbumAsync(7, default), "wrong album rejected");
        var album = await net.AlbumAsync(7, default);
        album.Songs[0] = album.Songs[0] with { Id = 100 };
        Check((await net.AlbumAsync(7, default)).Songs[0].Id == 2 && wire.Calls == 2, "Netease failed read not saved and arrays isolated");
        net.SetSession(null);
        Check((await net.AlbumAsync(7, default)).Songs[0].Id == 3, "Netease session reset clears results");

        using var simultaneous = new QqProvider();
        var unblock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var albums = Install(simultaneous, _ => new { req_0 = new { code = 0, data = new
        {
            basicInfo = new { albumMid = "Album1", albumName = "Test" }
        } } }, unblock.Task);
        using var leaving = new CancellationTokenSource();
        var opener = simultaneous.AlbumAsync("Album1", leaving.Token);
        var others = Enumerable.Range(0, 31).Select(_ => simultaneous.AlbumAsync("Album1", default)).ToArray();
        leaving.Cancel();
        await Reject<OperationCanceledException>(opener, "QQ first reader leaves");
        unblock.SetResult();
        var results = await Task.WhenAll(others).WaitAsync(TimeSpan.FromSeconds(5));
        Check(albums.Calls == 1 && results.All(x => x.Name == "Test"), "QQ 32 overlapping opens issue one HTTP handler call");
        await simultaneous.AlbumAsync("Album1", default);
        Check(albums.Calls == 1, "QQ reopen uses completed album");

        using var qq = new QqProvider();
        var qqWire = Install(qq, n => new { req_0 = new { code = 0, data = new
        {
            songList = n == 1 ? [] : new[] { new { songInfo = new { mid = "track" + n, name = "test" } } },
            totalNum = 1
        } } });
        Task<QqPlaylistPage> Tracks(bool artist = false, int offset = 0) =>
            qq.CollectionTracksAsync("Artist1", artist, offset, default);
        Check((await Tracks()).Tracks.Length == 0, "QQ empty result");
        var page = await Tracks();
        page.Tracks[0] = page.Tracks[0] with { Mid = "changed" };
        Check((await Tracks()).Tracks[0].Mid == "track2" && qqWire.Calls == 2, "QQ skips empty and isolates arrays");
        await Tracks(true);
        await Tracks(true, 30);
        Check(qqWire.Calls == 4, "QQ artist and album pages isolated");
        qq.SetSession(null);
        await Tracks();
        Check(qqWire.Calls == 5, "QQ session reset clears results");
    }
}
