using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HuayuanMusic.Provider.Qq;
using HuayuanMusic.Provider.Netease;
using KugouAvaloniaPlayer.Services;

// Diagnostic only. No saved login, desktop startup, provider I/O or stream opens.
var verify = args.Length==2 && args[1]=="--verify-scopes";
var dir=Path.GetFullPath(verify ? args[0] : args.Single());
AssemblyLoadContext.Default.Resolving+=(ctx,name)=>{
    var file=Path.Combine(dir,name.Name+".dll");
    return File.Exists(file)?ctx.LoadFromAssemblyPath(file):null;
};
var app=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(dir,"HuayuanMusic.P17.Nightflight.dll"));
var type=app.GetType("HuayuanPreview.CorePlaybackAdapter",true)!;
const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
var adapter=RuntimeHelpers.GetUninitializedObject(type);
FieldInfo Field(string name)=>type.GetField(name,flags)??throw new MissingFieldException(name);
void Set(string name,object value)=>Field(name).SetValue(adapter,value);
foreach(var name in new[]{"providerTrackKeys","providerSources","queueReferences","items","qqSources","providerArtworkAccounts","providerMetadata","deferredDesktopIds","missingLocal","unavailable"})
    Set(name,Activator.CreateInstance(Field(name).FieldType)!);
using var qq=new QqProvider();
using var net=new NeteaseProvider();
using var life=new CancellationTokenSource();
Set("qq",qq);
Set("netease",net);
Set("qqLifetime",life);
Set("neteaseLifetime",life);
Set("providerId",1000000);
var refs=(IDictionary)Field("queueReferences").GetValue(adapter)!;
var handles=(List<string>)Field("providerSources").GetValue(adapter)!;
int checks=0;
void Check(bool pass,string description)
{
    if(!pass)throw new Exception(description);
    Console.WriteLine($"PASS {++checks} {description}");
}
var current=new List<int>();
object? Capture(int id,Guid entry)
{
    var row=Activator.CreateInstance(app.GetType("HuayuanPreview.CoreQueueEntry",true)!,entry,id);
    return type.GetMethod("CaptureReference",flags)!.Invoke(adapter,[row,refs[id]]);
}
int? Restore(object reference)=>(int?)type.GetMethod("RestoreQueueReference",flags)!.Invoke(adapter,[reference]);
void Remove(int id)=>type.GetMethod("RemoveProviderRegistration",flags)!.Invoke(adapter,[id]);
void Inspect(string name,string field,object song,object fresh)
{
    var admit=type.GetMethod("Admit"+name,flags)!;
    int Add(object value)=>(int)admit.Invoke(adapter,[value,false])!;
    string oldScope=new('A',64), newScope=new('B',64);
    bool CanPersist(int id,string scope){
        var r=refs[id]!;
        return (bool)r.GetType().GetMethod("Matches",flags)!.Invoke(r,[true,scope])! && (bool)r.GetType().GetMethod("Valid",flags)!.Invoke(r,null)!;
    }
    Set(field,oldScope);
    var first=Add(song);
    if(!CanPersist(first,oldScope)||CanPersist(first,newScope))throw new Exception("fixture scope");
    var originalHandle=handles.Last();
    var same=Add(song);
    if(same!=first)throw new Exception("same scope control");
    Set(field,newScope);
    var again=Add(song);
    var activeHandle=handles.Last();
    var control=Add(fresh);
    if(!CanPersist(control,newScope))throw new Exception("fresh control");
    Console.WriteLine($"{name} sameReuse={same==first} changedReuse={again==first} eligibleUnderNewScope={CanPersist(again,newScope)} freshMatches={CanPersist(control,newScope)}");
    if(!verify)return;
    var key=((Dictionary<int,string>)Field("providerTrackKeys").GetValue(adapter)!)[first];
    bool Reusable(int id)=>(bool)type.GetMethod("CanReuseRegistration",flags)!.Invoke(adapter,[id,key])!;
    Check(first!=again && Add(song)==again && Reusable(again) && !Reusable(first),name+" scope-specific reuse");
    Check(!ProviderStreamRegistry.Allows(originalHandle) && ProviderStreamRegistry.Allows(activeHandle),name+" old handle denied");
    Check(CanPersist(first,oldScope) && Capture(first,Guid.NewGuid())==null &&
          Capture(again,Guid.NewGuid())!=null && Restore(refs[first]!)==null,name+" old reference unchanged and excluded");
    var items=(IDictionary)Field("items").GetValue(adapter)!;
    type.GetMethod("RebuildPathIndex",flags)!.Invoke(adapter,null);
    bool Auto(int id)=>(bool)type.GetMethod("CanPlayAutomatically",flags)!.Invoke(adapter,[items[id]])!;
    Check(!Auto(first) && Auto(again),name+" auto playback skips only the stale entry");
    Remove(first);
    Check(!handles.Contains(originalHandle) && ProviderStreamRegistry.Allows(activeHandle),name+" isolated cleanup");
    if(name=="Qq")qq.SetSession(null);else net.SetSession(null);
    var guest=Add(song);
    var guestHandle=handles.Last();
    Check(guest!=again && Add(song)==guest && !ProviderStreamRegistry.Allows(activeHandle) &&
          Capture(again,Guid.NewGuid())==null && Reusable(guest),name+" signout and guest reuse");
    Set(field,new string('C',64));
    if(name=="Qq")qq.SetSession(new QqSession("67890","fixture",null,null,null,0,null,null));
    else net.SetSession(new NeteaseSession("next-fixture",null));
    int changed=Add(song);
    Check(changed!=again && changed!=guest && !ProviderStreamRegistry.Allows(guestHandle) &&
          Restore(refs[again]!)==null && Restore(refs[guest]!)==changed,name+" account switch and guest metadata restore");
    current.Add(changed);
}
void Roundtrip()
{
    var ids=Enumerable.Range(0,4).Select(_=>Guid.NewGuid()).ToArray();
    var data=new object?[]{Capture(current[0],ids[0]),new {Entry=ids[1],LocalTrack=17},
        Capture(current[1],ids[2]),Capture(current[0],ids[3])};
    var json=System.Text.Json.JsonSerializer.Serialize(new {Version=2,Entries=data,Selected=ids[3],
        Mode=2,Original=ids.Reverse().ToArray(),PositionSeconds=15d});
    var saved=type.GetNestedType("SavedQueue",BindingFlags.NonPublic)!;
    var snapshot=saved.GetMethod("Read",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[json])!;
    var entries=(Array)saved.GetProperty("Entries")!.GetValue(snapshot)!;
    object? Value(int i,string property)=>entries.GetValue(i)!.GetType().GetProperty(property)!.GetValue(entries.GetValue(i));
    Check(Enumerable.Range(0,4).All(i=>(Guid)Value(i,"Entry")! ==ids[i]) && (int)Value(1,"LocalTrack")! ==17 &&
          (Guid)saved.GetProperty("Selected")!.GetValue(snapshot)! ==ids[3],"mixed JSON preserves separate occurrences and local ID");
    foreach(int id in current)Remove(id);
    var first=Restore(Value(0,"Reference")!);
    var other=Restore(Value(2,"Reference")!);
    Check(first!=null && other!=null && first!=other && first==Restore(Value(3,"Reference")!) &&
          !current.Contains(first.Value) && !current.Contains(other.Value),"restore re-registers sources and shares only same scope");
    qq.SetSession(null);
    Check(Restore(Value(0,"Reference")!)==null && Restore(Value(2,"Reference")!)==other,"QQ logout leaves Netease valid");
    life.Cancel();
    Check(handles.All(handle=>!ProviderStreamRegistry.Allows(handle)),"provider lifetime cancellation");
    foreach(var id in refs.Keys.Cast<int>().ToArray())Remove(id);
    Check(handles.Count==0 && ProviderStreamRegistry.Count==0,"release registrations on teardown");
    using var nextLife=new CancellationTokenSource();
    Set("neteaseLifetime",nextLife);
    var restored=Restore(Value(2,"Reference")!);
    Check(restored!=null && restored!=other && ProviderStreamRegistry.Allows(handles.Single()),"fresh lifetime restores valid entry");
    nextLife.Cancel();
}
try{
    qq.SetSession(new QqSession("12345","fixture",null,null,null,0,null,null));
    net.SetSession(new NeteaseSession("fixture",null));
    var q=new QqTrack("testMid","fixture","a","b",120,null,false,"testMid"){SongId=3};
    var n=new NeteaseTrack(3,"fixture","a","b",120,null);
    Inspect("Qq","qqQueueScope",q,q with {Mid="otherMid",MediaMid="otherMid",SongId=4});
    Inspect("Netease","neteaseQueueScope",n,n with {Id=4});
    if(verify)Roundtrip();
}finally{
    life.Cancel();
    foreach(var handle in handles)ProviderStreamRegistry.Remove(handle);
}
Console.WriteLine($"remainingHandles={ProviderStreamRegistry.Count}");
if(ProviderStreamRegistry.Count!=0)throw new Exception("leaked handles");
