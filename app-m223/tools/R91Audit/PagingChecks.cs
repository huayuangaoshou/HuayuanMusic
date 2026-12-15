using System.Reflection;
using System.Text.Json;
using HuayuanMusic.Provider.Contracts;
using HuayuanMusic.Provider.Netease;
using HuayuanMusic.Provider.Qq;

internal static partial class PagingChecks
{
    private sealed class Fixture(Func<int, object> reply, Task? delay) : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            int call = Interlocked.Increment(ref Calls);
            if (delay != null) await delay.WaitAsync(ct);
            return new HttpResponseMessage
            {
                Content = new StringContent(JsonSerializer.Serialize(reply(call)))
            };
        }
    }

    private static Fixture Install(object provider, Func<int, object> reply, Task? delay = null)
    {
        var field = provider.GetType().GetField("api", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((HttpClient)field.GetValue(provider)!).Dispose();
        var handler = new Fixture(reply, delay);
        field.SetValue(provider, new HttpClient(handler));
        return handler;
    }

    public static async Task Run()
    {
        int count = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new Exception(name);
            Console.WriteLine($"PASS {++count} {name}");
        }
        async Task Reject<E>(Func<Task> action, string name) where E : Exception
        {
            try { await action(); }
            catch (E) { Check(true, name); return; }
            throw new Exception(name);
        }

        using var net = new NeteaseProvider();
        var fixture = Install(net, n => n switch
        {
            1 => new { code = 200, playlist = new { id = 9, trackIds = Enumerable.Range(1, 151)
                .Select(i => new { id = i == 3 ? 1 : i }) } },
            2 => new { code = 200, songs = new[] { 151, 150, 1 }.Select(id => new { id, name = "test" }) },
            3 => new { code = 200 },
            4 => new { code = 200, songs = new[] { new { id = 151, name = "tail" } } },
            5 => new { code = 200, playlist = new { id = 9, trackIds = Array.Empty<object>() } },
            6 => new { code = 200, playlist = new { id = 8, trackIds = Array.Empty<object>() } },
            _ => throw new Exception("unexpected request")
        });
        await Reject<InvalidOperationException>(() => { net.OpenPlaylist(9); return Task.CompletedTask; }, "private list requires session");
        var pager = net.OpenPlaylist(9, false);
        Check(fixture.Calls == 0, "opening is lazy");
        List<long> ids = [];
        void Append(NeteaseTrack[] tracks) => ids.AddRange(tracks.Select(t => t.Id));
        await pager.ReadNextAsync(Append, default);
        Check(fixture.Calls == 2 && pager.Offset == 150 && pager.HasMore, "index plus first batch only");
        Check(ids.SequenceEqual([1L, 1L, 150L]), "ordered duplicates and missing rows");
        await Reject<InvalidDataException>(() => pager.ReadNextAsync(Append, default), "malformed detail rejected");
        Check(ids.Count == 3 && pager.Offset == 150 && fixture.Calls == 3, "failure preserves position without retry");
        await pager.ReadNextAsync(Append, default);
        Check(fixture.Calls == 4 && ids.Last() == 151 && pager.Offset == 151 && !pager.HasMore, "manual retry reuses index");
        Check(!await pager.ReadNextAsync(Append, default) && fixture.Calls == 4, "end has no requests");
        var empty = net.OpenPlaylist(9, false);
        await empty.ReadNextAsync(Append, default);
        Check(!empty.HasMore && fixture.Calls == 5 && ids.Count == 4, "empty list skips detail");
        await Reject<InvalidDataException>(() => net.OpenPlaylist(9, false).ReadNextAsync(Append, default), "foreign index rejected");
        var stale = net.OpenPlaylist(9, false);
        net.SetSession(null);
        await Reject<UnauthorizedAccessException>(() => stale.ReadNextAsync(Append, default), "retired Netease reader rejected");
        Check(fixture.Calls == 6, "no retired request");

        using var qq = new QqProvider();
        var wire = Install(qq, n => new { req_0 = new { code = 0, data = new
        {
            hasmore = n == 1 ? 1 : 0, songlist = new[] { new { mid = "" }, new { mid = "test" + n } }
        } } });
        var q = qq.OpenPlaylist(8);
        List<string> mids = [];
        void Collect(QqTrack[] rows) => mids.AddRange(rows.Select(t => t.Mid));
        await q.ReadNextAsync(Collect, default);
        Check(q.Offset == 2 && q.HasMore && wire.Calls == 1 && mids.Count == 1, "QQ counts filtered slots");
        await q.ReadNextAsync(Collect, default);
        Check(q.Offset == 4 && !q.HasMore && mids.SequenceEqual(["test1", "test2"]), "QQ final page");
        var retired = qq.OpenPlaylist(8);
        qq.SetSession(null);
        await Reject<UnauthorizedAccessException>(() => retired.ReadNextAsync(Collect, default), "retired QQ reader rejected");
        Check(wire.Calls == 2, "QQ no stale request");

        using var bad = new QqProvider();
        var badWire = Install(bad, n => new { req_0 = new { code = 0, data = n switch
        {
            1 => (object)new { tid = 9, songlist = Array.Empty<object>() },
            2 => new { tid = 8 },
            3 => new { tid = 8, songlist = Array.Empty<object>(), hasmore = 1 },
            _ => new { tid = 8, songlist = Array.Empty<object>(), hasmore = 0 }
        } } });
        var retry = bad.OpenPlaylist(8);
        foreach (var label in new[] { "foreign QQ list", "missing QQ rows", "empty QQ continuation" })
            await Reject<InvalidDataException>(() => retry.ReadNextAsync(Collect, default), label);
        Check(retry.Offset == 0 && retry.HasMore && mids.Count == 2, "QQ failure preserves cursor");
        await retry.ReadNextAsync(Collect, default);
        Check(!retry.HasMore && badWire.Calls == 4, "valid empty QQ end");

        var source = new TaskCompletionSource<PlaylistPage<int>>();
        var delayed = new PlaylistPager<int>(default, (_, _) => source.Task);
        using var cancel = new CancellationTokenSource();
        int published = 0;
        void Publish(int[] _) => published++;
        var pending = delayed.ReadNextAsync(Publish, cancel.Token);
        Check(!await delayed.ReadNextAsync(Publish, default), "double click ignored");
        cancel.Cancel();
        source.SetResult(new([1], 1, false));
        await Reject<OperationCanceledException>(() => pending, "late response rejected");
        Check(published == 0 && delayed.Offset == 0, "cancelled page uncommitted");
        var invalid = new PlaylistPager<int>(default, (_, _) => Task.FromResult(new PlaylistPage<int>([], 0, true)));
        await Reject<InvalidDataException>(() => invalid.ReadNextAsync(Publish, default), "non advancing offset rejected");
        var filtered = new PlaylistPager<int>(default, (_, _) => Task.FromResult(new PlaylistPage<int>([], 50, true)));
        await filtered.ReadNextAsync(Publish, default);
        Check(filtered.Offset == 50 && filtered.HasMore, "unavailable page can advance");
    }
}
