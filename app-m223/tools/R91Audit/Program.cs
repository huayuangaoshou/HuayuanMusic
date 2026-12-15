using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HuayuanMusic.Provider.Qq;
using HuayuanMusic.Provider.Netease;
using KugouAvaloniaPlayer.Services;

// Diagnostic only. No saved login, desktop startup, provider I/O or stream opens.
var dir=Path.GetFullPath(args.Single());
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
foreach(var name in new[]{"providerTrackKeys","providerSources","queueReferences","items","qqSources"})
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
    var same=Add(song);
    if(same!=first)throw new Exception("same scope control");
    Set(field,newScope);
    var again=Add(song);
    var control=Add(fresh);
    if(!CanPersist(control,newScope))throw new Exception("fresh control");
    Console.WriteLine($"{name} sameReuse={same==first} changedReuse={again==first} eligibleUnderNewScope={CanPersist(again,newScope)} freshMatches={CanPersist(control,newScope)}");
}
try{
    qq.SetSession(new QqSession("12345","fixture",null,null,null,0,null,null));
    net.SetSession(new NeteaseSession("fixture",null));
    var q=new QqTrack("testMid","fixture","a","b",120,null,false,"testMid"){SongId=3};
    var n=new NeteaseTrack(3,"fixture","a","b",120,null);
    Inspect("Qq","qqQueueScope",q,q with {Mid="otherMid",MediaMid="otherMid",SongId=4});
    Inspect("Netease","neteaseQueueScope",n,n with {Id=4});
}finally{
    life.Cancel();
    foreach(var handle in handles)ProviderStreamRegistry.Remove(handle);
}
Console.WriteLine($"remainingHandles={ProviderStreamRegistry.Count}");
if(ProviderStreamRegistry.Count!=0)throw new Exception("leaked handles");
