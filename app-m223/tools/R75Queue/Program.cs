using System.Runtime.Loader;
using System.Text.Json;
using HuayuanMusic.Provider.Kugou;
using HuayuanMusic.Provider.Netease;
using HuayuanMusic.Provider.Qq;
using KugouAvaloniaPlayer.Models;
using KugouAvaloniaPlayer.Services;
using KugouAvaloniaPlayer.ViewModels;

namespace HuayuanPreview;

internal sealed partial class CorePlaybackAdapter
{
    static void Main(string[] args)
    {
        var candidate = Path.GetFullPath(args[0]);
        AssemblyLoadContext.Default.Resolving += (ctx,name) =>
        {
            var file=Path.Combine(candidate,name.Name+".dll");
            return File.Exists(file) ? ctx.LoadFromAssemblyPath(file) : null;
        };
        if (args.Skip(1).SequenceEqual(new[]{"--benchmark"})) Benchmark();
        else Run(candidate);
    }

    static void Benchmark()
    {
        foreach (var count in new[]{100,1000,5000})
        {
            var songs = Enumerable.Range(0,count).Select(i=>new SongItem {
                QueueEntryId=Guid.NewGuid(), LocalTrackId=i%100+1, LocalSourceType="LocalFile",
                LocalFilePath=Path.Combine(AppContext.BaseDirectory,(i%100)+".wav")
            }).ToArray();
            var original = songs.Reverse().Select(song=>new SongItem {
                QueueEntryId=song.QueueEntryId, LocalTrackId=song.LocalTrackId,
                LocalSourceType="LocalFile", LocalFilePath=song.LocalFilePath
            }).ToArray();
            var queue=new PlaybackQueueManager();
            void Restore()=>queue.RestoreExact(songs,original,PlayMode.Shuffle);
            Restore();
            var times=new double[7];
            var bytes=new long[7];
            for(int i=0;i<times.Length;i++)
            {
                var allocated=GC.GetAllocatedBytesForCurrentThread();
                var start=System.Diagnostics.Stopwatch.GetTimestamp();
                Restore();
                times[i]=System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                bytes[i]=GC.GetAllocatedBytesForCurrentThread()-allocated;
            }
            if(!queue.PlaybackQueue.SequenceEqual(songs)||!queue.OriginalQueue.SequenceEqual(original))
                throw new InvalidOperationException("order changed");
            Console.WriteLine($"restore n={count} runs=7 median_ms={times.Order().ElementAt(3):F3} allocated_bytes={bytes.Order().ElementAt(3)}");
        }
    }

    static void Run(string candidate)
    {
        int passed=0;
        void Check(bool ok,string label)
        {
            if(!ok) throw new Exception(label);
            Console.WriteLine($"PASS {++passed} {label}");
        }
        const string transient="https://example.invalid/cover?private=fixture";
        var qScope=QueueScope([1,2,3]);
        var nScope=QueueScope([4,5,6]);
        var q=QueueReference.From(new QqTrack("mid123","Q","s","a",123,transient,true,"media"){SongId=17},qScope);
        var n=QueueReference.From(new NeteaseTrack(19,"N","s","a",124,transient),nScope);
        var kg=new CatalogTrack(new string('a',32),"K","s","a",125);
        Guid[] ids=Enumerable.Range(0,6).Select(_=>Guid.NewGuid()).ToArray();
        SavedEntry[] rows=[new(ids[0],1,null),new(ids[1],0,null,q),new(ids[2],0,null,n),
            new(ids[3],0,kg),new(ids[4],0,null,q),new(ids[5],1,null)];
        var snapshot=new SavedQueue("mock",ids[4],PlayMode.Shuffle,rows,ids.Reverse().ToArray(),38.25,true,2);
        var json=JsonSerializer.Serialize(snapshot);
        Check(!json.Contains("https:") && !json.Contains("private") && !json.Contains("provider-stream:"),"no temporary URLs or handles");
        var restored=SavedQueue.Read(json)!;
        Check(restored.Version==2 && restored.Entries.SequenceEqual(rows),"four sources roundtrip");
        Check(restored.Entries[1].Reference!.Qq is {PayPlay:true,SongId:17,MediaMid:"media"},"QQ metadata");
        Check(restored.Entries[2].Reference!.Netease?.Id==19,"Netease identity");
        Check(q.Valid() && n.Valid() && q.Matches(true,qScope) && n.Matches(true,nScope),"saved login scopes");
        Check(!q.Matches(true,nScope) && !n.Matches(false,nScope) && !q.Matches(true,null),"changed and missing sessions");
        Check((n with { Scope=GuestScope }).Matches(false,null),"guest catalog");
        Check(!(q with {Netease=n.Netease}).Valid() && !(q with {Qq=q.Qq! with {Mid="bad:id"}}).Valid(),"ambiguous and malformed reference");
        var songs=rows.ToDictionary(e=>e.Entry,e=>new SongItem{QueueEntryId=e.Entry,LocalTrackId=e.LocalTrack,
            LocalSourceType=e.LocalTrack!=0?"LocalFile":"ProviderStream", Name="synthetic",
            LocalFilePath=Path.Combine(AppContext.BaseDirectory,(e.Reference?.Qq?.Mid ?? e.Reference?.Netease?.Id.ToString() ?? e.Online?.Id ?? "local")+".wav")});
        var manager=new PlaybackQueueManager();
        var ordered=restored.Order(songs);
        manager.RestoreExact(ordered.Visible,ordered.Original,restored.Mode);
        Check(manager.PlaybackQueue.Select(x=>x.QueueEntryId).SequenceEqual(ids),"Core visible order and duplicate entries");
        Check(manager.IsShuffleMode && manager.OriginalQueue.Select(x=>x.QueueEntryId).SequenceEqual(ids.Reverse()),"Core original order and shuffle");
        Check(restored.ResumePosition(manager.PlaybackQueue[4].QueueEntryId)==38.25 && restored.ResumePosition(ids[1])==0,"progress only on selected occurrence");
        Check(manager.GetAutomaticSuccessor(songs[ids[0]])==songs[ids[1]],"restored shuffle follows visible mixed sources");
        manager.AddToNext(songs[ids[4]],songs[ids[0]]);
        Check(manager.GetAutomaticSuccessor(songs[ids[0]])==songs[ids[4]] &&
            manager.OriginalQueue.IndexOf(songs[ids[4]])==manager.OriginalQueue.IndexOf(songs[ids[0]])+1,
            "priority updates both orders");
        Check(manager.PlaybackQueue.Select(x=>x.QueueEntryId).ToHashSet().SetEquals(ids) &&
            manager.PlaybackQueue.Count==ids.Length,"priority preserves all occurrences");
        Guid[] Place(QueuePlacement mode,params int[] selected) =>
            PlaceEntries(ids,selected.Select(i=>ids[i]).ToArray(),mode,ids[2]);
        Guid[] Order(params int[] indexes)=>indexes.Select(i=>ids[i]).ToArray();
        Check(Place(QueuePlacement.Up,1,2,4).SequenceEqual(Order(1,2,0,4,3,5)),"move disjoint blocks up");
        Check(Place(QueuePlacement.Down,1,2,4).SequenceEqual(Order(0,3,1,2,5,4)),"move disjoint blocks down");
        Check(Place(QueuePlacement.Up,0,1,4).SequenceEqual(Order(0,1,2,4,3,5))&&
            Place(QueuePlacement.Down,1,4,5).SequenceEqual(Order(0,2,1,3,4,5)),"boundary block stays in place");
        Check(Place(QueuePlacement.Next,0,2,5).SequenceEqual(Order(1,2,0,5,3,4)),"next skips current occurrence");
        Check(PlaceEntries(ids,Order(1,4),QueuePlacement.Next,Guid.Empty).SequenceEqual(Order(1,4,0,2,3,5)),"next without current");
        Check(PlaceEntries(ids.Reverse().ToArray(),Order(0,4),QueuePlacement.Next,ids[2]).SequenceEqual(Order(5,3,2,0,4,1)),"priority matches visible order across shuffle");
        Check(ListPositions(ids,Order(0,2,3),3,true).SequenceEqual(new[]{0,2,3}),"preserve appended and interleaved entries");
        Check(ListPositions(ids,Order(0,2,3),2,true).Length==0,"filtered list resets playback context");
        Check(ListPositions(ids,Order(0,3,2),3,true).Length==0,"reordered list resets playback context");
        Check(ListPositions(ids,Order(0,2,3),3,false).Length==0,"other source cannot inherit queue");
        Check(ContinuePriority(ids,Order(5),ids[0],ids[0],Order(1,2)).SequenceEqual(Order(1,2,5)),"next requests FIFO");
        Check(ContinuePriority(ids,Order(4),ids[1],ids[0],Order(1,2)).SequenceEqual(Order(2,4)),"advance inside priority");
        Check(ContinuePriority(ids,Order(1),ids[0],ids[0],Order(1,2)).SequenceEqual(Order(2,1)),"repeat without duplicate");
        Check(ContinuePriority(ids,Order(5),ids[0],ids[0],Order(3,2)).SequenceEqual(Order(5)),"reorder invalidates priority");
        Check(PlaceEntries(ids,ids,QueuePlacement.Up,Guid.Empty).SequenceEqual(ids),"all selected stable");
        bool PlacementRejected(Guid[] selection,Guid current)
        {
            try { PlaceEntries(ids,selection,QueuePlacement.Next,current); return false; }
            catch(InvalidOperationException){return true;}
        }
        Check(PlacementRejected([Guid.NewGuid()],ids[1])&&PlacementRejected(Order(1,1),ids[0])&&PlacementRejected(Order(1),Guid.NewGuid()),"stale selection or anchor rejected");
        var keys=new[]{"local:7","qq:7","netease:7","local:7","qq:7","local:7"};
        var keyed=ids.Zip(keys,(id,key)=>(id,key)).ToArray();
        var duplicates=DuplicateEntries(keyed,ids[3]).ToHashSet();
        Check(duplicates.SetEquals(new[]{ids[0],ids[4],ids[5]}),"later active occurrence wins without combining sources");
        Check(DuplicateEntries(keyed,Guid.Empty).SequenceEqual(new[]{ids[3],ids[4],ids[5]}),"first occurrence wins without selection");
        var edit=new QueueUndo(manager.PlaybackQueue.ToArray(),manager.OriginalQueue.ToArray(),restored.Mode,ids[3],duplicates);
        manager.RecordNavigation(songs[ids[2]],songs[ids[3]]);
        manager.EditOrder(edit.Survivors(edit.Visible),edit.Survivors(edit.Original));
        Check(manager.GetPrevious(songs[ids[3]])==songs[ids[2]],"dedup keeps shuffle history");
        var kept=manager.PlaybackQueue.Select(s=>s.QueueEntryId).ToArray();
        Check(edit.Matches(kept,edit.Mode)&&ReferenceEquals(manager.PlaybackQueue.Single(s=>s.QueueEntryId==ids[3]),songs[ids[3]]),"current instance preserved");
        Check(!edit.Matches(kept.Reverse(),edit.Mode)&&!edit.Matches(kept,PlayMode.Normal)&&
            !edit.Matches(kept.Append(Guid.NewGuid()),edit.Mode),"stale undo rejected");
        manager.EditOrder(edit.Visible,edit.Original);
        Check(manager.PlaybackQueue.SequenceEqual(edit.Visible)&&manager.OriginalQueue.SequenceEqual(edit.Original)&&
            !edit.Matches(manager.PlaybackQueue.Select(s=>s.QueueEntryId),edit.Mode),"both orders restored once");
        manager.Clear();
        var cleared=edit with {Removed=ids.ToHashSet()};
        Check(cleared.Matches([],cleared.Mode)&&!edit.Matches([],edit.Mode),"empty queue only matches full clear");
        manager.EditOrder(cleared.Visible,cleared.Original);
        Check(manager.IsShuffleMode&&manager.PlaybackQueue.SequenceEqual(edit.Visible),"clear undo restores shuffle");
        songs.Remove(ids[1]);songs.Remove(ids[4]);
        ordered=restored.Order(songs);
        manager.RestoreExact(ordered.Visible,ordered.Original,restored.Mode);
        Check(manager.PlaybackQueue.Select(x=>x.QueueEntryId).SequenceEqual(new[]{ids[0],ids[2],ids[3],ids[5]}) &&
            restored.ResumePosition(manager.PlaybackQueue[0].QueueEntryId)==0,"missing provider keeps other sources without seek");
        Check(SavedQueue.Read(JsonSerializer.Serialize(new{Entries=new[]{new{Entry=ids[0],LocalTrack=1,Online=(CatalogTrack?)null}},Original=new[]{ids[0]},Mode=0}))?.Version==1,"legacy snapshot");
        Check(SavedQueue.Read(JsonSerializer.Serialize(snapshot with {Version=3}))==null,"unknown version");
        Check(SavedQueue.Read(JsonSerializer.Serialize(snapshot with {Entries=[rows[0],rows[0]]}))==null,"duplicate GUID");
        Check(SavedQueue.Read(JsonSerializer.Serialize(snapshot with {Entries=[rows[1] with {LocalTrack=1}]}))==null,"conflicting sources");
        Check((restored with {Original=[]}).Order(songs).Original.SequenceEqual(ordered.Visible),"broken original order recovery");
        string[] before = ["local:1","local:2","local:1","local:3"];
        string[] sorted = ["local:1","local:1","local:3","local:2"];
        Check(SameQueueOrder(before,before.ToArray()),"same order can reuse queue IDs");
        Check(!SameQueueOrder(before,sorted),"duplicate list reordered must rebuild");
        Check(!SameQueueOrder(before,before.Take(3)) && !SameQueueOrder(["local:1"],["other:1"]),"different length or source cannot reuse");
        var local = sorted.Select((key,i)=>new SongItem { QueueEntryId=ids[i], LocalTrackId=int.Parse(key[6..]),
            LocalSourceType="LocalFile", LocalFilePath=key+".wav", Name=key }).ToArray();
        var switcher=new PlaybackQueueManager();
        switcher.SetupQueue(local[1],local);
        var otherList=new[]{local[1].NewQueueEntry(),local[3].NewQueueEntry()};
        switcher.SetupQueue(otherList[0],otherList);
        Check(switcher.PlaybackQueue.SequenceEqual(otherList)&&switcher.OriginalQueue.SequenceEqual(otherList)&&
            !switcher.PlaybackQueue.Any(local.Contains),"playlist B replaces A even with shared song");
        switcher.AddToEnd([local[1]]);
        Check(switcher.PlaybackQueue.Count==3&&switcher.PlaybackQueue.Take(2).SequenceEqual(otherList)&&
            switcher.PlaybackQueue.Last().QueueEntryId!=otherList[0].QueueEntryId&&
            switcher.PlaybackQueue.Last().LocalTrackId==local[1].LocalTrackId,"explicit append duplicates at tail");
        switcher.AddToNext(switcher.PlaybackQueue.Last(),otherList[0]);
        Check(switcher.PlaybackQueue[2]==otherList[1]&&switcher.PlaybackQueue[0]==otherList[0],"play next is distinct from append");
        switcher.SetMode(PlayMode.Shuffle,otherList[0]);
        switcher.SetupQueue(local[1],local);
        Check(switcher.PlaybackQueue.First()==local[1]&&switcher.OriginalQueue.SequenceEqual(local),"shuffle starts on selected duplicate");
        switcher.SetMode(PlayMode.Normal,local[1]);
        Check(switcher.PlaybackQueue.SequenceEqual(local),"unshuffle restores replacement list order");
        var nav=new PlaybackQueueManager();
        nav.RestoreExact(local,local,PlayMode.Normal);
        Check(nav.GetAutomaticSuccessor(local[^1])==local[0] && nav.GetPrevious(local[0])==local[^1],"normal wrap both ways");
        var prepared=nav.GetAutomaticSuccessor(local[0]);
        Check(prepared==local[1] && prepared!=local[0],"duplicate next occurrence");
        nav.Move(1,3);
        Check(nav.GetAutomaticSuccessor(local[0])==local[2] && nav.GetAutomaticSuccessor(local[0])!=prepared,"move invalidates prepared occurrence");
        nav.Remove(local[2]);
        Check(nav.GetAutomaticSuccessor(local[0])==local[3] && nav.GetAutomaticSuccessor(local[2])==null,"removed successor and detached current");
        nav.SetMode(PlayMode.Sequential,local[1]);
        Check(nav.GetAutomaticSuccessor(local[1])==null && nav.GetPrevious(local[0])==local[0],"sequential boundaries");
        nav.SetMode(PlayMode.RepeatOne,local[0]);
        Check(nav.GetAutomaticSuccessor(local[0])==local[0] && nav.GetNext(local[0])==local[3],"repeat one permits manual next");
        nav.RestoreExact(local,local,PlayMode.Shuffle);
        nav.RecordNavigation(local[0],local[1]);
        nav.RecordNavigation(local[1],local[2]);
        Check(nav.GetPrevious(local[1])==local[0],"shuffle skips stale self history");
        nav.RecordNavigation(local[0],local[1]);
        nav.RecordNavigation(local[1],local[2]);
        nav.Remove(local[1]);
        Check(nav.GetPrevious(local[2])==local[0],"shuffle skips removed occurrence");
        nav.RestoreExact(local,local,PlayMode.Normal);
        bool stable=true;
        for(int iteration=0;iteration<100;iteration++)
        {
            nav.SetMode(PlayMode.Shuffle,local[1]);
            stable &= nav.PlaybackQueue[0]==local[1] && nav.PlaybackQueue.ToHashSet().SetEquals(local) &&
                nav.PlaybackQueue.Count==local.Length;
            nav.SetMode(PlayMode.Normal,local[1]);
            stable &= nav.PlaybackQueue.SequenceEqual(local);
        }
        Check(stable,"100 shuffle roundtrips with duplicate occurrences");
        nav.RestoreExact([local[0]],[local[0]],PlayMode.Normal);
        Check(nav.GetAutomaticSuccessor(local[0])==null,"single item avoids overlapping preload");
        nav.SetMode(PlayMode.RepeatOne,local[0]);
        Check(nav.GetAutomaticSuccessor(local[0])==local[0],"repeat one single item");
        nav.Clear();
        Check(nav.GetAutomaticSuccessor(null)==null && nav.GetNext(null)==null && nav.GetPrevious(null)==null,"empty queue");
        var orderedManager=new PlaybackQueueManager();
        orderedManager.SetupQueue(local[1],local);
        Check(orderedManager.PlaybackQueue[1].QueueEntryId==ids[1] &&
            orderedManager.GetNext(local[1])?.LocalTrackId==3,"Core follows newly sorted list after second duplicate");
        Check(SelectSurvivor(ids[4],ids,songs.ContainsKey)==ids[5],"missing selection advances in visible shuffle order");
        Check(SelectSurvivor(ids[3],ids,songs.ContainsKey)==ids[3],"unchanged queue selection wins");
        Check(SelectSurvivor(ids[1],ids,id=>id==ids[0] || id==ids[4])==ids[4],"skip consecutive missing tracks");
        Check(SelectSurvivor(ids[5],ids,id=>id==ids[0] || id==ids[3])==ids[3],"missing tail selects previous");
        Check(SelectSurvivor(Guid.NewGuid(),ids,songs.ContainsKey)==ids[0],"unknown selection uses first survivor");
        Check(SelectSurvivor(ids[4],ids,_=>false)==Guid.Empty,"no survivors means no selection");
        var filtered=SavedQueue.Capture("mock",ids[4],PlayMode.Shuffle,rows.Where(r=>songs.ContainsKey(r.Entry)).ToArray(),
            ids.Reverse().ToArray(),38.25,true,ids);
        var savedFiltered=SavedQueue.Read(JsonSerializer.Serialize(filtered))!;
        Check(savedFiltered.Selected==ids[5] && !savedFiltered.WasPlaying && savedFiltered.ResumePosition(ids[5])==0,
            "capture skips lost session without transferring progress");
        var partial=SavedQueue.Capture(null,ids[0],PlayMode.Sequential,[rows[5]],ids,71,true,ids);
        Check(partial.Selected==ids[5] && partial.PositionSeconds==0,"same local track different occurrence starts at zero");
        var exact=SavedQueue.Capture(null,ids[5],PlayMode.Sequential,[rows[0],rows[5]],ids,71,true,ids);
        Check(exact.Selected==ids[5] && exact.WasPlaying && exact.ResumePosition(ids[5])==71 &&
            exact.ResumePosition(ids[0])==0,"selected duplicate alone retains position");
        var originalLocal=orderedManager.PlaybackQueue.ToArray();
        bool Rejected(SongItem[] view,SongItem[] order)
        {
            try { orderedManager.RestoreExact(view,order,PlayMode.Shuffle); return false; }
            catch(InvalidOperationException) { return orderedManager.PlaybackQueue.SequenceEqual(originalLocal) &&
                orderedManager.OriginalQueue.SequenceEqual(originalLocal) && !orderedManager.IsShuffleMode; }
        }
        Check(Rejected([local[0],local[0]],local[..2]),"duplicate visible ID rejected before clearing");
        Check(Rejected(local[..2],[local[0],local[0]]),"duplicate original ID rejected before clearing");
        Check(Rejected(local[..2],[local[0]]),"missing original entry rejected");
        Check(Rejected([local[0]],[new SongItem{ QueueEntryId=local[0].QueueEntryId,LocalFilePath="different.wav" }]),
            "wrong song with same entry ID rejected");
        Check(Rejected([new SongItem()],[new SongItem()]),"empty ID rejected");
        Check(Rejected([local[0]],[local[1]]),"same track different occurrence rejected");
        Check(Rejected(new SongItem[PlaybackQueueManager.MaxQueueSize+1],[]),"queue limit retained");

        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
        var type=typeof(PlaybackQueueManager).Assembly.GetType("KugouAvaloniaPlayer.Services.EmbeddedCoverIndex`1",true)!
            .MakeGenericType(typeof(object));
        var index=Activator.CreateInstance(type,[3])!;
        var put=type.GetMethod("Put",flags)!.CreateDelegate<Action<string,object>>(index);
        int Size()=>(int)type.GetProperty("Count",flags)!.GetValue(index)!;
        object? Get(string key)
        {
            object?[] parameters=[key,null];
            return (bool)type.GetMethod("TryGet",flags)!.Invoke(index,parameters)! ? parameters[1] : null;
        }
        var keeper=new object();
        put("a",keeper); put("b",keeper); put("c",keeper);
        Check(Get("a")==keeper,"embedded cover hit");
        put("d",keeper);
        Check(Get("b")==null && Get("a")==keeper && Size()==3,"least recently used cover key evicted");
        for(int i=0;i<10000;i++) put(i.ToString(),keeper);
        Check(Size()==3 && Get("9999")==keeper,"cover index bounded across 10000 unique keys");
        put("9999",local);
        Check(Size()==3 && Get("9999")==local,"cover refresh keeps one entry");
        type.GetMethod("Clear",flags)!.Invoke(index,null);
        Check(Size()==0 && Get("9999")==null,"cover index cleared");

        var app=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(candidate,"HuayuanMusic.P17.Nightflight.dll"));
        var seekType=app.GetType("HuayuanPreview.PlaybackSnapshot",true)!;
        var seekState=Activator.CreateInstance(seekType)!;
        var accepts=seekType.GetMethod("AcceptsSeek",flags)!.CreateDelegate<Func<Guid,double,bool>>(seekState);
        var occurrence=Guid.NewGuid();
        Check(!accepts(Guid.Empty,0),"no seek without selection");
        seekType.GetProperty("CurrentEntryId")!.SetValue(seekState,occurrence);
        Check(accepts(occurrence,0)&&accepts(occurrence,42.5),"active entry accepts seek");
        Check(!accepts(occurrence,double.NaN)&&!accepts(occurrence,double.PositiveInfinity)&&!accepts(occurrence,-1),"invalid position rejected");
        seekType.GetProperty("CurrentEntryId")!.SetValue(seekState,Guid.NewGuid());
        Check(!accepts(occurrence,42.5),"repeated track with another entry rejects stale seek");
        var presentation=app.GetType("HuayuanPreview.R2.CorePresentation",true)!;
        var viewModel=System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(presentation);
        presentation.GetField("favoriteIds",flags)!.SetValue(viewModel,new HashSet<int>());
        var contains=presentation.GetMethod("IsLocalFavorite",flags)!.CreateDelegate<Func<int,bool>>(viewModel);
        void SetFavorites(int[] favorites)
        {
            var snapshotType=app.GetType("HuayuanPreview.PlaybackSnapshot",true)!;
            var state=Activator.CreateInstance(snapshotType)!;
            snapshotType.GetProperty("Favorites")!.SetValue(state,favorites);
            presentation.GetField("state",flags)!.SetValue(viewModel,state);
        }
        SetFavorites(Enumerable.Range(1,5000).ToArray());
        Check(contains(5000)&&!contains(5001),"large favorites index");
        SetFavorites([4,7,7]);
        Check(!contains(5000)&&contains(7)&&!contains(5),"favorite changes invalidate index");
        SetFavorites([]);
        Check(!contains(7),"clear favorites invalidates index");
        Check((restored with {PositionSeconds=double.NaN}).ResumePosition(ids[4])==0,"invalid seek discarded");
    }
}
