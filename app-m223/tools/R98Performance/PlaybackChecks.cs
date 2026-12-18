using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Controls;
using HuayuanPreview;
using HuayuanPreview.R2;

internal static class PlaybackChecks
{
    const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    static T Stub<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static void Set(object target, string name, object value) =>
        (target.GetType().GetField(name, Private) ?? target.GetType().GetField($"<{name}>k__BackingField", Private)
            ?? throw new MissingFieldException(name)).SetValue(target, value);
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }

    public static void Run(bool verify)
    {
        var shell = Stub<ShellModel>();
        var player = Stub<CorePresentation>();
        var queue = new Dictionary<Guid, TrackRow>();
        var initial = new PlaybackSnapshot();
        Set(shell, "Player", player);
        Set(player, "queueViews", queue);
        Set(player, "state", initial);
        var snapshot = typeof(ShellModel).GetMethod("OnSnapshot", Private)!.CreateDelegate<Action>(shell);
        WorkspaceState Workspace(string field)
        {
            var owner = Stub<WorkspaceState>();
            Set(owner, "Host", shell);
            Set(owner, "Lists", new Dictionary<R2Page,ListBox>());
            Set(owner, "previous", initial);
            Set(shell, field, owner);
            return owner;
        }
        var local = Workspace("LocalWorkspace");
        var net = Workspace("neteaseWorkspace");
        var kg = Workspace("kugouWorkspace");
        var qq = Workspace("qqWorkspace");
        var adapter = RuntimeHelpers.GetUninitializedObject(typeof(ShellModel).Assembly.GetType("HuayuanPreview.CorePlaybackAdapter", true)!);
        var sources = adapter.GetType().GetField("qqSources", Private)!;
        sources.SetValue(adapter, Activator.CreateInstance(sources.FieldType));
        Set(shell, "Adapter", adapter);
        int events = 0, unrelated = 0;
        TrackRow Row(int id, WorkspaceState owner, string key, long member = 0)
        {
            var row = new TrackRow(new CoreTrack(id, key, "Track " + id, "", "", 60, null), owner,
                memberId: member, listId: 1);
            row.PropertyChanged += (_, e) =>
            {
                events++;
                if (e.PropertyName is not ("IsCurrent" or "IsPlaying")) unrelated++;
            };
            return row;
        }
        InteractionController Add(WorkspaceState owner, TrackRow[] rows)
        {
            var list = new ListBox { ItemsSource = rows };
            owner.Lists.Add(new R2Page("test", list), list);
            return InteractionController.Attach(list, owner, player, false);
        }
        var rows = Enumerable.Range(1, 10000).Select(i => Row(i, local, "file-" + i)).ToArray();
        var copy1 = Row(1, local, "file-1", 1);
        var copy2 = Row(1, local, "file-1", 2);
        var online = Row(1, net, "netease:1");
        var artist = Row(1, kg, "kugou-concept:account:track");
        var other = Row(1, kg, "kugou-concept:other:track");
        var catalog = Add(local, rows);
        var search = Add(local, [rows[0], rows[3]]);
        var members = Add(local, [copy1, rows[1], copy2]);
        var netList = Add(net, [online]);
        var kgList = Add(kg, [artist, other]);
        var empty = Add(qq, []);
        var qrow = Row(1, qq, "qq:1");
        var qlist = Add(qq, [qrow]);
        Guid Enqueue(TrackRow row)
        {
            var id = Guid.NewGuid();
            queue[id] = new TrackRow(row.Track, local, id);
            return id;
        }
        if (verify)
        {
            var cues=typeof(WorkspaceState).GetField("playlistCues",Private)!;
            foreach (var workspace in new[]{local,net})
                cues.SetValue(workspace,Activator.CreateInstance(cues.FieldType));
            var assign=typeof(WorkspaceState).GetMethod("FromPlaylist",Private)!;
            var origin=typeof(TrackRow).GetProperty("Origin",Private)!;
            object? Mark(WorkspaceState workspace,TrackRow row,long id)
            {
                assign.Invoke(workspace,new object[]{row,id});
                return origin.GetValue(row);
            }
            var source=Mark(local,copy1,1);
            Check(source!=null && ReferenceEquals(source,Mark(local,copy2,1)),"stable playlist source");
            Check(!ReferenceEquals(source,Mark(local,copy2,2)) && !ReferenceEquals(source,Mark(net,online,1)),
                "same song and same numeric ID across workspaces do not imply the same source");
            Check(origin.GetValue(rows[0])==null,"library row has no inferred source");
        }
        var a = Enqueue(rows[0]);
        var b = Enqueue(rows[^1]);
        var again = Enqueue(rows[0]);
        var n = Enqueue(online);
        var k = Enqueue(artist);
        if (verify)
        {
            var route=typeof(CorePresentation).GetMethod("PlaybackFor",BindingFlags.Static|BindingFlags.NonPublic)!;
            string Mode(TrackRow row,bool search)=>route.Invoke(null,new object[]{row,search})!.ToString()!;
            foreach(var row in new[]{copy1,artist,online,qrow})
                Check(Mode(row,false)=="List" && Mode(row,true)=="SearchResult","provider independent list and search intent");
            Check(Mode(queue[a],false)=="QueueEntry"&&Mode(queue[a],true)=="QueueEntry","queue selection never replaces");
        }
        void Publish(Guid id, bool playing)
        {
            Set(player, "state", initial with { CurrentEntryId = id, Playing = playing });
            snapshot();
        }
        if (verify)
        {
            var sample = typeof(CorePresentation).GetMethod("SampleProgress",Private)!.CreateDelegate<Action<bool>>(player);
            int ticks = 0;
            player.PropertyChanged += (_,e)=>{ if(e.PropertyName==nameof(player.PlaybackFraction)) ticks++; };
            void Position(double position,double duration)
            {
                Set(player,"state",initial with { Position=position, Duration=duration });
                sample(true);
            }
            Position(30,120);
            Check(player.PlaybackFraction==0.25,"queue progress");
            Position(130,120);
            Check(player.PlaybackFraction==1,"queue progress capped");
            Position(30,0);
            Check(player.PlaybackFraction==0&&ticks==3,"unknown duration resets queue progress");
            Set(player,"state",initial);
        }
        var coldBytes = GC.GetAllocatedBytesForCurrentThread();
        var coldStart = Stopwatch.GetTimestamp();
        Publish(a, true);
        var coldMs = Stopwatch.GetElapsedTime(coldStart).TotalMilliseconds;
        coldBytes = GC.GetAllocatedBytesForCurrentThread() - coldBytes;
        Check(catalog.ListPlayback==player && members.CurrentListPosition=="第 1 行" && netList.ListPlayback==null,"list playback anchored to matching source");
        Check(catalog.HasCurrentTrack && members.HasCurrentTrack && search.HasCurrentTrack, "all matching lists");
        Check(copy1.IsPlaying && copy2.IsPlaying && !online.IsCurrent && !netList.HasCurrentTrack, "duplicates and source isolation");
        events = unrelated = 0;
        Publish(a, false);
        Check(copy1.IsCurrent && !copy1.IsPlaying && catalog.HasCurrentTrack, "pause retains highlight");
        if (verify) Check(events == 3 && unrelated == 0, "only three distinct pause notifications");
        events = 0;
        Publish(a, false);
        Check(events == 0, "unchanged snapshot");
        Publish(again, true);
        Check(queue[again].IsPlaying && !queue[a].IsCurrent && copy2.IsPlaying, "queue occurrence identity");
        Publish(n, true);
        Check(online.IsPlaying && netList.HasCurrentTrack && !catalog.HasCurrentTrack && !copy1.IsCurrent, "platform switch");
        Publish(Enqueue(qrow), true);
        Check(qlist.HasCurrentTrack && qrow.IsPlaying && !online.IsCurrent, "QQ isolation");
        Publish(k, true);
        Check(artist.IsPlaying && !other.IsCurrent && kgList.HasCurrentTrack && !empty.HasCurrentTrack, "account isolation");
        Publish(Guid.Empty, false);
        Check(!kgList.HasCurrentTrack && !artist.IsCurrent, "stop");
        Publish(a, true);
        Publish(b, true);
        Check(catalog.CurrentListPosition=="第 10000 行" && members.ListPlayback==null && members.CurrentListPosition=="","advance and clear list indicator");
        Check(!members.HasCurrentTrack && !search.HasCurrentTrack && rows[^1].IsPlaying, "leave filtered list");
        events = unrelated = 0;
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 100; i++)
        {
            var id = (i & 1) == 0 ? a : b;
            Publish(id, true);
            Publish(id, false);
            Publish(id, true);
        }
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Console.WriteLine(JsonSerializer.Serialize(new { ms, allocated, events, unrelated, coldMs, coldBytes }));
        if (!verify) return;
        Check(events == 1200 && unrelated == 0, "bounded transport updates");

        // Replacing the view, filtering, incremental append and resort must invalidate the old positions.
        var list = local.Lists.Values.First();
        var currentIndex = typeof(InteractionController).GetMethod("CurrentIndex", Private)!.CreateDelegate<Func<int>>(catalog);
        Check(currentIndex() == 9999, "last row");
        var items = new Avalonia.Collections.AvaloniaList<TrackRow> { rows[2], rows[^1] };
        list.ItemsSource = items;
        Check(currentIndex() == 1, "replace source");
        items.RemoveAt(1);
        catalog.RefreshCurrentState();
        Check(!catalog.HasCurrentTrack && currentIndex()==-1, "filtered out");
        items.Add(rows[^1]);
        catalog.RefreshCurrentState();
        Check(catalog.HasCurrentTrack && currentIndex()==1, "appended current");
        items.Move(1, 0);
        Check(currentIndex() == 0, "reordered");
        items.Clear();
        Check(currentIndex() == -1, "cleared");
        var queueList = new ListBox { ItemsSource = new[] { queue[a], queue[again] } };
        var drawer = InteractionController.Attach(queueList, local, player, true);
        var queueIndex = typeof(InteractionController).GetMethod("CurrentIndex", Private)!.CreateDelegate<Func<int>>(drawer);
        Publish(again, true);
        Check(queueIndex() == 1 && !queue[a].IsCurrent, "second queue entry only");
        if (verify)
        {
            var type = typeof(InteractionController);
            var browse = type.GetMethod("MarkManualScroll", Private)!;
            var follow = type.GetMethod("FollowCurrent", Private)!;
            var manual = type.GetField("manualBrowse", Private)!;
            bool Browsing(InteractionController target) => (bool)manual.GetValue(target)!;
            browse.Invoke(drawer, null);
            Publish(a, true);
            follow.Invoke(drawer, new object[]{false});
            Check(Browsing(drawer) && !Browsing(catalog) && queueIndex()==0, "browse lock is per view and follows identity only");
            follow.Invoke(drawer, new object[]{true});
            Check(!Browsing(drawer), "reopen resets browse lock");
            browse.Invoke(drawer, null);
            var revision = type.GetField("browseRevision", Private)!;
            var old = revision.GetValue(drawer)!;
            browse.Invoke(drawer, null);
            Set(player,"uiError","");
            var finish = type.GetMethod("FollowPlayedRowAsync", Private)!;
            void Complete(object stamp) => ((Task)finish.Invoke(drawer,new object[]{queue[a], stamp, Task.CompletedTask})!).GetAwaiter().GetResult();
            Complete(old);
            Check(Browsing(drawer), "scroll supersedes stale completion");
            Complete(revision.GetValue(drawer)!);
            Check(!Browsing(drawer), "successful explicit play resumes follow");
            Publish(again,true);
        }
        queue.Remove(again);
        Publish(again, true);
        Check(!members.HasCurrentTrack && !copy1.IsCurrent, "same entry lost mapping");
        Publish(Guid.Empty, false);
        Check(queueIndex() == -1, "stopped queue");
    }
}
