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
        var candidate = Path.GetFullPath(args.Single());
        AssemblyLoadContext.Default.Resolving += (ctx,name) =>
        {
            var file=Path.Combine(candidate,name.Name+".dll");
            return File.Exists(file) ? ctx.LoadFromAssemblyPath(file) : null;
        };
        Run();
    }

    static void Run()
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
        Check((restored with {PositionSeconds=double.NaN}).ResumePosition(ids[4])==0,"invalid seek discarded");
    }
}
