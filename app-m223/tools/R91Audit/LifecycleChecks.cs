using System.Reflection;
using System.Runtime.CompilerServices;
using KugouAvaloniaPlayer.Services;
using KugouAvaloniaPlayer.ViewModels;
using HuayuanMusic.Provider.Contracts;

internal static class LifecycleChecks
{
    private sealed class Module(string id):IProviderModule,IProviderPlaylistReader
    {
        public string ProviderId => id;
        public ProviderCapability Capabilities => ProviderCapability.PlaylistRead;
        public IProviderPlaylistReader PlaylistReader => this;
        public int Disposals;
        public void Dispose()=>Disposals++;
        public CancellationToken Observed;
        public TaskCompletionSource<IReadOnlyList<ProviderPlaylist>>? Gate;
        public IReadOnlyList<ProviderPlaylist> Data(string name)=>[new(id,"list",name,[])];
        public Task<IReadOnlyList<ProviderPlaylist>> ReadAsync(string alias,CancellationToken token)
        {
            Observed=token;
            return Gate?.Task ?? Task.FromResult(Data("current"));
        }
    }

    internal static void MixedQueue(object adapter,Action<bool,string> check)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=adapter.GetType();
        FieldInfo Field(string name)=>type.GetField(name,flags)!;
        void Set(string name,object value)=>Field(name).SetValue(adapter,value);
        void Invoke(string name,params object[] args)=>type.GetMethod(name,flags)!.Invoke(adapter,args);
        foreach(var field in new[]{"qqLoadFailures","neteaseLoadFailures"})
            Set(field,Activator.CreateInstance(Field(field).FieldType)!);
        using var qqLife=new CancellationTokenSource();
        using var netLife=new CancellationTokenSource();
        Set("qqLifetime",qqLife);
        Set("neteaseLifetime",netLife);

        var queue=new PlaybackQueueManager();
        var root=Field("root").FieldType;
        var playerType=root.GetProperty("Player")!.PropertyType;
        var player=RuntimeHelpers.GetUninitializedObject(playerType);
        playerType.GetField("_queueManager",flags)!.SetValue(player,queue);
        Set("root",Activator.CreateInstance(root,null,player,null,queue,null,null)!);
        var items=(Dictionary<int,SongItem>)Field("items").GetValue(adapter)!;
        var keys=(Dictionary<int,string>)Field("providerTrackKeys").GetValue(adapter)!;
        var handles=(List<string>)Field("providerSources").GetValue(adapter)!;
        SongItem ByKey(string key)=>items[keys.Single(p=>p.Value==key &&
            ProviderStreamRegistry.Allows(items[p.Key].LocalFilePath)).Key].NewQueueEntry();
        var qq=ByKey("qq:testMid");
        var net=ByKey("netease:3");
        var kgHandle=ProviderStreamRegistry.Register(()=>true,_=>throw new Exception("no media expected"),"");
        handles.Add(kgHandle);
        keys[99]="kugou-concept:fixture:song";
        var kg=items[99]=new SongItem{LocalSourceType="ProviderStream",LocalFilePath=kgHandle};
        var local=new SongItem{LocalTrackId=7,LocalSourceType="LocalFile",LocalFilePath="fixture.wav"}.NewQueueEntry();
        var second=local.NewQueueEntry();
        SongItem[] rows=[qq,local,kg.NewQueueEntry(),net,qq.NewQueueEntry(),second];
        queue.RestoreExact(rows,rows.Reverse().ToArray(),KugouAvaloniaPlayer.Models.PlayMode.Shuffle);
        // Keep this in-memory fixture from scheduling desktop cache writes.
        playerType.GetField("_isRestoringCachedQueue",flags)!.SetValue(player,true);
        playerType.GetProperty("CurrentPlayingSong")!.SetValue(player,second);
        var failures=(Dictionary<string,string>)Field("unavailable").GetValue(adapter)!;
        foreach(var key in new[]{"local:7","qq:testMid","netease:3","kugou-concept:fixture:song"})failures[key]="fixture";
        Invoke("RetireQq",true);
        check(qqLife.IsCancellationRequested && !netLife.IsCancellationRequested &&
            !ProviderStreamRegistry.Allows(qq.LocalFilePath) && ProviderStreamRegistry.Allows(net.LocalFilePath),
            "QQ retirement cancels only QQ");
        check(queue.PlaybackQueue.SequenceEqual(new[]{local,rows[2],net,second}) &&
            queue.OriginalQueue.SequenceEqual(queue.PlaybackQueue.Reverse()),"both QQ occurrences removed from both orders");
        check(!failures.ContainsKey("qq:testMid") && failures.Count==3,"unrelated failure state retained");
        Invoke("ProviderRevoked");
        check(!ProviderStreamRegistry.Allows(kgHandle) && ProviderStreamRegistry.Allows(net.LocalFilePath) &&
            queue.PlaybackQueue.SequenceEqual(new[]{local,net,second}),"Kugou revocation isolates Netease and local");
        Invoke("RetireNetease",true);
        check(netLife.IsCancellationRequested && handles.Count==0 && keys.Count==0 &&
            ProviderStreamRegistry.Count==0,"last provider releases remaining handles");
        check(queue.PlaybackQueue.SequenceEqual(new[]{local,second}) && queue.OriginalQueue.SequenceEqual(new[]{second,local})
            && ReferenceEquals(playerType.GetProperty("CurrentPlayingSong")!.GetValue(player),second)
            && failures.Count==1 && failures.ContainsKey("local:7"),"local selection and duplicate order survive");
    }

    internal static async Task Run(Assembly app,Action<bool,string> check)
    {
        var type=app.GetType("HuayuanPreview.ControlledProviderHost",true)!;
        using var host=(IDisposable)Activator.CreateInstance(type)!;
        object? Call(string method,params object[] args)=>type.GetMethod(method)!.Invoke(host,args);
        Task<IReadOnlyList<ProviderPlaylist>> Read(string id)=>
            (Task<IReadOnlyList<ProviderPlaylist>>)Call("ReadAsync",id,"fixture",CancellationToken.None)!;
        string Snapshot()=>((IReadOnlyList<ProviderPlaylist>)type.GetMethod("Snapshot",[typeof(string),typeof(string)])!
            .Invoke(host,["primary","fixture"])!).Single().Name;
        var primary=new Module("primary");
        var other=new Module("other");
        Call("Mount",primary);Call("Mount",other);
        check(!(bool)Call("IsEnabled","primary")!,"mount requires enable");
        Call("Enable","primary");Call("Enable","other");
        await Read("primary");
        foreach(var action in new[]{"disable","remount","dispose"})
        {
            var old=primary;
            var gate=old.Gate=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var late=Read("primary");
            var observed=old.Observed;
            // Invalidate uses CancelAsync. Keep the simulated request in flight until its
            // linked token observes cancellation, otherwise completion can dispose the link first.
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = observed.Register(() => cancelled.TrySetResult());
            old.Gate=null;
            Call("Enable","primary");
            check(!observed.IsCancellationRequested,action+" redundant enable retains pending work");
            if(action=="disable")Call("Disable","primary");
            else if(action=="remount")Call("Unmount","primary");
            else host.Dispose();
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
            check(observed.IsCancellationRequested,action+" cancels pending request");
            if(action!="dispose")
            {
                check(Snapshot()=="current","last confirmed metadata retained");
                check((await Read("other")).Single().Name=="current","other provider still active");
                if(action=="remount")
                {
                    check(old.Disposals==1,"retired module disposed once");
                    primary=new Module("primary");
                    Call("Mount",primary);
                }
                Call("Enable","primary");
                await Read("primary");
            }
            gate.SetResult(old.Data("stale"));
            bool rejected=false;
            try {await late.WaitAsync(TimeSpan.FromSeconds(3));}
            catch(Exception ex) when(ex is OperationCanceledException or UnauthorizedAccessException){rejected=true;}
            check(rejected && Snapshot()=="current",action+" late result rejected");
        }
        host.Dispose();
        check(primary.Disposals==1 && other.Disposals==1,"dispose idempotent");
    }
}
