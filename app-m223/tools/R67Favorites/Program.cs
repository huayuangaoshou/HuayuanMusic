using HuayuanMusic.Provider.Contracts;
using System.Reflection;
using System.Text.Json;
using HuayuanMusic.Provider.Netease;
using HuayuanMusic.Provider.Qq;
using HuayuanPreview.R2;

int passed = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine($"PASS {++passed} {name}");
}
async Task Reject<T>(Func<Task> run, string name) where T : Exception
{
    try { await run(); } catch (T) { Check(true, name); return; }
    throw new Exception(name);
}

var n = new NeteaseProvider();
var net = new Fixture(n);
net.Add(new {code=803});
var qr=await n.PollQrAsync("synthetic-key",default);
Check(qr.Session is {MusicU:"fixture",Nmtid:"synthetic",CsrfToken:"offline"},"Netease QR bound cookies");
var account=JsonSerializer.Deserialize<NeteaseSession>(JsonSerializer.Serialize(qr.Session))!;
Check(account==qr.Session,"Netease session roundtrip");
n.SetSession(account);
net.Add(new { code=200,account=new { id=17 }, profile=new {nickname="fixture"} });
await n.ProfileAsync(default);
void Likes(params int[] ids) => net.Add(new {code=200,ids});
Likes();
var nl = (await n.LoadFavoriteLibraryAsync(17, default))!;
Check(n.CanWriteFavorites(nl),"Netease bound profile");
Likes();
var wrong = (await n.LoadFavoriteLibraryAsync(18, default))!;
await Reject<UnauthorizedAccessException>(()=>n.SetLikedTrackAsync(wrong,3,true,default),"Netease wrong identity blocked");
foreach(var target in new[]{true,false})
{
    net.Add(new {code=200});
    Likes(target ? [3] : []);
    nl = await n.SetLikedTrackAsync(nl,3,target,default);
    Check(nl.Ids.Contains(3)==target,"Netease confirmed "+target);
}
net.Add(new {code=200});
Likes();
Likes();
await Reject<InvalidDataException>(()=>n.SetLikedTrackAsync(nl,3,true,default),"Netease stale success");
net.Add(new {code=200});
net.Add(new {code=200,ids=new[]{0}});
await Reject<InvalidDataException>(()=>n.SetLikedTrackAsync(nl,3,false,default),"Netease malformed readback");
net.Add(new {code=403});
await Reject<NeteaseLikeRejectedException>(()=>n.SetLikedTrackAsync(nl,3,true,default),"Netease rejection");
net.Add(new {code=-460});
try { await n.SetLikedTrackAsync(nl,3,true,default); throw new Exception("missing rejection"); }
catch (NeteaseLikeRejectedException ex) { Check(ex.Code==-460 && net.Left==0,"Netease -460 preserved"); }
foreach (var target in new[]{true,false})
{
    net.Add(new {code=200});
    Likes(target ? [] : [3]);
    Likes(target ? [3] : []);
    nl=await n.SetLikedTrackAsync(nl,3,target,default);
    Check(nl.Ids.Contains(3)==target,"Netease deferred "+target);
}
net.Add(new {code=200},()=>n.SetSession(new NeteaseSession("other",null)));
await Reject<UnauthorizedAccessException>(()=>n.SetLikedTrackAsync(nl,3,true,default),"Netease switched during write");
Check(net.Left==0 && net.Writes==9,"Netease no retries");

n.SetSession(account);
net.Add(new {code=200,account=new {id=17},profile=new {nickname="fixture"}});
await n.ProfileAsync(default);
Likes();
var stale=(await n.LoadFavoriteLibraryAsync(17,default))!;
net.Add(new {code=301});
await Reject<NeteaseLikeRejectedException>(()=>n.SetLikedTrackAsync(stale,3,true,default),"Netease expired on write");
Check(!n.HasSession && net.Left==0 && net.Writes==10,"Netease no guest fallback");
n.SetSession(new NeteaseSession("simulated",null));
net.Add(new {code=200,account=new {id=17},profile=new {nickname="fixture"}});
await n.ProfileAsync(default);
Likes(3);
var readOnly=(await n.LoadFavoriteLibraryAsync(17,default))!;
Check(readOnly.Ids.Contains(3) && !n.CanWriteFavorites(readOnly),"Netease read-only session");
await Reject<UnauthorizedAccessException>(()=>n.SetLikedTrackAsync(readOnly,3,false,default),"Netease missing write authorization");
Check(net.Writes==10 && net.Left==0,"Netease read-only made no write");

var q = new QqProvider();
var qq = new Fixture(q);
foreach(var input in new[]{"uin=12x345","uin=00000","uin=o012345; qqmusic_uin=54321","uin=12345; uin=54321"})
    await Reject<InvalidDataException>(()=>q.ImportCookieAsync(input+"; qm_keyst=synthetic-key-for-offline-tests",default),"QQ reject malformed or ambiguous identity");
q.SetSession(new QqSession("00123","fixture",null,null,null,0,null,null));
var track=new QqTrack("mockMid","test","a","b",120,null,false,"mockMid"){SongId=3};
void Q(object data, Action? hook=null) => qq.Add(new { req_0=new { code=0,data } },hook);
void Index(int count,int dir=201,int id=10) => Q(new { v_playlist=new[]{new {tid=id,dirName="我喜欢",dirId=dir,songNum=count}} });
void Page(bool liked,int id=10)
{
    Index(liked?1:0,201,id);
    Q(new {code=0,hasmore=0,songlist=liked ? new[]{new {mid="mockMid",name="test",id=3}} : []});
}
Index(0,999);
Check(await q.LoadFavoriteLibraryAsync(default)==null,"QQ user playlist rejected");
Page(false);
var ql=(await q.LoadFavoriteLibraryAsync(default))!;
void Identity(long id=3,string mid="mockMid") => Q(new {track_info=new {id,mid}});
void State(bool liked,Action? hook=null)
{
    Index(liked?1:0);
    Q(new {code=0,tid=10,songlist=liked ? new[]{new {mid="mockMid",name="test",id=3}} : [],hasmore=0},hook);
}
void Before(bool target=true) { Identity(); State(!target); }
void Receipt(long dir=201,long id=10) => Q(new {retCode=0,result=new {dirId=dir,tid=id}});
async Task Stage(QqFavoriteFailure stage,long? code,int? nested=null)
{
    try { await q.SetLikedAsync(ql,track,true,default); throw new Exception("missing rejection"); }
    catch (QqFavoriteWriteRejectedException ex)
    {
        Check(ex.Stage==stage && ex.Code==code && ex.NestedResultCode==nested && qq.Left==0,"QQ "+stage);
    }
}
Identity();
qq.Add(new {code=1000});
await Stage(QqFavoriteFailure.Status,1000);
Check(qq.Writes==0 && q.IsCurrentFavoriteLibrary(ql),"QQ 1000 before write keeps read session");
Identity();
Index(1,201,11);
await Stage(QqFavoriteFailure.LibraryChanged,null);
Identity();
Q(new {v_playlist=new[]{new {tid=10,dirId=201,songNum=0},new {tid=10,dirId=201,songNum=0}}});
await Stage(QqFavoriteFailure.LibraryChanged,null);
Identity();
Index(0);
Q(new {code=0,songlist=Array.Empty<object>(),total_song_num=2,hasmore=0});
await Stage(QqFavoriteFailure.Status,null);
Identity();
Index(2);
Q(new {code=0,songlist=new[]{new {id=9,mid="other",name="other"}},hasmore=1,total_song_num=2});
Q(new {code=0,songlist=new[]{new {id=3,mid="mockMid",name="test"}},hasmore=0,total_song_num=2});
ql=await q.SetLikedAsync(ql,track,true,default);
Check(ql.Tracks.SetEquals(new[]{"mockMid","other"}) && qq.Writes==0,"QQ fresh two-page snapshot replaces stale library");
Identity(7);
await Stage(QqFavoriteFailure.Identity,null);
Identity(3,"MockMid");
await Stage(QqFavoriteFailure.Identity,null);
Identity();
Index(1);
Q(new {code=0,songlist=new[]{new {mid="mockMid",id=4,name="wrong"}},hasmore=0});
await Stage(QqFavoriteFailure.Status,null);
Identity();
Index(0);
Q(new {code=0,tid=11,songlist=Array.Empty<object>(),hasmore=0});
await Stage(QqFavoriteFailure.Status,null);
foreach(var target in new[]{true,false})
{
    Identity();State(target);
    ql=await q.SetLikedAsync(ql,track,target,default);
    Check(ql.Tracks.Contains(track.Mid)==target && qq.Writes==0,"QQ skip matching "+target);
}
foreach(var target in new[]{true,false})
{
    Before(target);
    Receipt();
    State(target);
    ql=await q.SetLikedAsync(ql,track,target,default);
    Check(ql.Tracks.Contains(track.Mid)==target,"QQ confirmed "+target);
}
Check(qq.Actions.SequenceEqual(new[]{"AddSonglist","DelSonglist"}),"QQ exact add and remove");
Before();
Receipt();
State(false);
State(false);
await Stage(QqFavoriteFailure.NotReflected,0);
Before();
qq.Add(new {code=403});
await Stage(QqFavoriteFailure.Gateway,403);
Before();
qq.Add(new {req_0=new {code=7,data=new {retCode="not-a-code"}}});
await Stage(QqFavoriteFailure.Module,7);
Before();
Q(new {});
await Stage(QqFavoriteFailure.InvalidReply,null);
Before();
Q(new {retCode=-1});
await Stage(QqFavoriteFailure.Business,-1);
foreach(var target in new[]{true,false})
{
    Before(target);
    Receipt(0,0);
    State(!target);
    State(target);
    ql=await q.SetLikedAsync(ql,track,target,default);
    Check(ql.Tracks.Contains(track.Mid)==target,"QQ deferred "+target);
}
Before();
Receipt(201,11);
await Stage(QqFavoriteFailure.LibraryChanged,null);
Before();
Receipt(0,0);
Index(1);
Q(new {code=0,songlist=Array.Empty<object>(),hasmore=0});
await Stage(QqFavoriteFailure.Confirmation,null);
var writesBeforeConfirmation=qq.Writes;
Before();
Receipt();
qq.Add(new {code=1000});
await Stage(QqFavoriteFailure.Confirmation,1000);
Check(qq.Writes==writesBeforeConfirmation+1 && q.IsCurrentFavoriteLibrary(ql),"QQ 1000 after submission no retry");
Before();
Q(new {retCode=0});
await Stage(QqFavoriteFailure.LibraryChanged,null);
Index(0);
Q(new {code=0});
await Reject<InvalidDataException>(()=>q.LoadFavoriteLibraryAsync(default),"QQ missing members");
Index(0);
Q(new {code=0,songlist=Array.Empty<object>(),hasmore=1});
await Reject<InvalidDataException>(()=>q.LoadFavoriteLibraryAsync(default),"QQ incomplete empty page");
Index(2);
Q(new {code=0,songlist=new[]{new {mid="mockMid"},new {mid="mockMid"}},hasmore=0});
await Reject<InvalidDataException>(()=>q.LoadFavoriteLibraryAsync(default),"QQ duplicate readback");
await Reject<ArgumentException>(()=>q.SetLikedAsync(ql,track with {SongId=0},true,default),"QQ missing identity");
await Reject<OperationCanceledException>(()=>q.SetLikedAsync(ql,track,true,new CancellationToken(true)),"QQ pre-cancelled");
using(var cancelled=new CancellationTokenSource())
{
    Identity();
    State(false,()=>cancelled.Cancel());
    await Reject<OperationCanceledException>(()=>q.SetLikedAsync(ql,track,true,cancelled.Token),"QQ cancelled before write");
}
var oldSession = ql;
var oldWrites = qq.Writes;
Identity();
State(false,()=>q.SetSession(null));
await Reject<UnauthorizedAccessException>(()=>q.SetLikedAsync(oldSession,track,true,default),"QQ switched before write");
Check(qq.Left==0 && qq.Writes==oldWrites,"QQ no cross-account mutation");
foreach(var (qqAccount,expiry) in new[]{("000",0L),("123x",0L),("123",1L)})
{
    q.SetSession(new QqSession(qqAccount,"fixture",null,null,null,expiry,null,null));
    int prior=qq.Requests;
    await Reject<UnauthorizedAccessException>(()=>q.LoadFavoriteLibraryAsync(default),"QQ invalid or expired session");
    Check(qq.Requests==prior,"QQ invalid account rejected before reading");
}
qq.ExpectedAccount="456";
q.SetSession(new QqSession("456","fixture",null,null,null,0,null,null));
Page(false);
ql=(await q.LoadFavoriteLibraryAsync(default))!;
Before();
Q(new {retCode=0},()=>q.SetSession(null));
await Reject<UnauthorizedAccessException>(()=>q.SetLikedAsync(ql,track,true,default),"QQ logout during write");
Check(qq.Left==0 && qq.Writes==14 && qq.Signed==14,"QQ signed writes only, no retries");
q.SetSession(new QqSession("456","fixture",null,null,null,0,null,null));
Page(false);
ql=(await q.LoadFavoriteLibraryAsync(default))!;
Identity();
qq.Add(new {req_0=new {code=1000}});
await Reject<UnauthorizedAccessException>(()=>q.SetLikedAsync(ql,track,true,default),"QQ rejected library session");
Check(!q.IsCurrentFavoriteLibrary(ql) && qq.Left==0 && qq.Writes==14,"QQ session rejection blocks write");

var activeQq = new QqSession("456","fixture",null,null,null,0,null,null);
q.SetSession(activeQq);
int startRequests=qq.Requests;
qq.Pages.Clear();
Index(120);
var sharedIndex=await q.LoadPlaylistIndexAsync(default);
object[] Songs(int offset,int count) => Enumerable.Range(offset,count)
    .Select(x=>(object)new {id=x+10,mid="m"+x,name="test"}).ToArray();
foreach(int offset in new[]{0,50,100})
    Q(new {code=0,tid=10,total_song_num=120,hasmore=offset<100,songlist=Songs(offset,Math.Min(50,120-offset))});
var displayed=await q.LoadFavoriteLibraryAsync(sharedIndex,default);
Check(displayed?.Tracks.Count==120 && qq.Requests-startRequests==4 &&
    qq.Pages.SequenceEqual(new[]{(0,50),(50,50),(100,50)}),"QQ shared index 120 tracks in four requests");
Index(32);
Q(new {code=0,songlist=Songs(0,30)});
Q(new {code=0,songlist=Songs(30,2)});
Check((await q.LoadFavoriteLibraryAsync(default))?.Tracks.Count==32 && qq.Pages.Last()==(30,50),"QQ short page without flags");
Index(2);
Q(new {code=0,hasmore=false,songlist=Songs(0,1)});
await Reject<InvalidDataException>(()=>q.LoadFavoriteLibraryAsync(default),"QQ conflicting end marker");
q.SetSession(new QqSession("456","fixture",null,null,null,0,null,null));
startRequests=qq.Requests;
Check(await q.LoadFavoriteLibraryAsync(sharedIndex,default)==null && qq.Requests==startRequests,"QQ stale index rejected locally");
q.SetSession(activeQq);
Page(false);
ql=(await q.LoadFavoriteLibraryAsync(default))!;
Before();
qq.Add(new {req_0=new {code=1000,data=new {retCode=0}}});
await Stage(QqFavoriteFailure.Module,1000,0);
startRequests=qq.Requests;
await Stage(QqFavoriteFailure.ReadOnly,1000);
Check(qq.Writes==15 && qq.Requests==startRequests && q.HasSession,"QQ refusal suppresses subsequent requests");
Page(false);
Check(await q.LoadFavoriteLibraryAsync(default)!=null && q.FavoriteWriteRefusal==1000,"QQ refusal preserves library reads");
var link=QqProvider.OfficialSongLink(track);
Check(link?.AbsoluteUri=="https://i2.y.qq.com/a/song/mockMid" && link.Query=="" && link.Fragment=="","QQ public song link only");
foreach(var bad in new[]{"","../m","m?x=1","other#mid","m%2f","m\n","a.b",new string('x',33)})
    Check(QqProvider.OfficialSongLink(track with {Mid=bad})==null,"QQ invalid song link rejected");
var beforeRecheck=qq.Writes;
startRequests=qq.Requests;
await Reject<InvalidDataException>(()=>q.RecheckFavoriteAsync(ql,track with {SongId=0},default),"QQ missing public identity");
await Reject<OperationCanceledException>(()=>q.RecheckFavoriteAsync(ql,track,new CancellationToken(true)),"QQ cancelled readback");
Check(qq.Requests==startRequests,"QQ invalid verification no transport");
State(true);
var checkedAdd=await q.RecheckFavoriteAsync(ql,track,default);
Check(checkedAdd.Tracks.Contains(track.Mid) && !ql.Tracks.Contains(track.Mid),"QQ external add reflected only after readback");
State(false);
var checkedRemove=await q.RecheckFavoriteAsync(checkedAdd,track,default);
Check(!checkedRemove.Tracks.Contains(track.Mid) && qq.Requests==startRequests+4,"QQ external removal verified");
Index(1);
Q(new {code=0,tid=10,songlist=new[]{new {mid="mockMid",name="test",id=4}},hasmore=0});
await Reject<InvalidDataException>(()=>q.RecheckFavoriteAsync(ql,track,default),"QQ readback song identity mismatch");
Index(0,201,99);
await Reject<QqFavoriteWriteRejectedException>(()=>q.RecheckFavoriteAsync(ql,track,default),"QQ readback playlist changed");
Check(qq.Writes==beforeRecheck && q.FavoriteWriteRefusal==1000 && qq.Left==0,"QQ readback never writes or unlocks");
q.SetSession(new QqSession("456","fixture",null,null,null,0,null,null));
startRequests=qq.Requests;
await Reject<UnauthorizedAccessException>(()=>q.RecheckFavoriteAsync(ql,track,default),"QQ stale verification rejected");
Check(qq.Requests==startRequests,"QQ stale verification no transport");
Check(q.FavoriteWriteRefusal==null,"QQ new login has independent write state");

bool state=false;
int writes=0, errors=0;
FavoriteSync Make()=>new(_=>state,_=>true,null,_=>{},(_,_)=>errors++,(_,target,ct)=>{
    writes++;
    if(writes==2) throw new IOException();
    state=target;return Task.FromResult(target);
});
var sync=Make();
sync.Toggle("a");sync.Toggle("a");
await sync.FinishAsync();
Check(!state && writes==0,"coalesce double click");
sync=Make();sync.Toggle("a");
Check(sync.IsPending("a")&&!sync.IsFavorite("a"),"pending not confirmed");
await sync.FinishAsync();
Check(state && writes==1 && !sync.HasPending,"shutdown drains pending");
sync=Make();sync.Toggle("a");await sync.FinishAsync();
Check(state && errors==1 && !sync.HasPending,"retain last confirmed on failure");
sync=Make();sync.Toggle("a");sync.Cancel();await sync.FinishAsync();
Check(writes==2 && errors==1,"session reset cancels intent");
var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var aborted=false;
sync=new FavoriteSync(_=>false,_=>true,null,_=>{},(_,_)=>errors++,async (_,target,ct)=>{
    started.SetResult();
    try { await Task.Delay(Timeout.Infinite,ct); }
    catch(OperationCanceledException){ aborted=true;throw; }
    return target;
});
sync.Toggle("b");
await started.Task.WaitAsync(TimeSpan.FromSeconds(4));
sync.Cancel();
await sync.FinishAsync();
Check(aborted && !sync.HasPending && errors==1,"inflight cancellation");
var scope=new SessionRequests();
var retired=scope.Capture();
var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
var staleBody=new MemoryStream();
var awaited=SessionRequests.RunAsync(retired,default,async _=>{await release.Task;return staleBody;});
scope.Invalidate();
release.SetResult(true);
await Reject<UnauthorizedAccessException>(()=>awaited,"late response rejected");
Check(!staleBody.CanRead,"discarded response disposed");
int sends=0;
await Reject<UnauthorizedAccessException>(()=>SessionRequests.RunAsync(retired,default,_=>Task.FromResult(++sends)),"old work blocked before dispatch");
Check(sends==0 && await SessionRequests.RunAsync(scope.Capture(),default,_=>Task.FromResult(++sends))==1,"new session permitted exactly once");
var waiting=SessionRequests.RunAsync(scope.Capture(),default,async ct=>{await Task.Delay(3000,ct);return 1;});
scope.Invalidate();
await Reject<UnauthorizedAccessException>(()=>waiting,"pending request cancelled by invalidation");
await Reject<OperationCanceledException>(()=>SessionRequests.RunAsync(scope.Capture(),new CancellationToken(true),_=>Task.FromResult(++sends)),"caller cancellation preserved");
var existing=new QqSession("12345","fixture",null,"prior",null,0,null,null);
var newer=existing with { MusicId="67890",Nickname="new" };
const string rawCookie="uin=o054321; qm_keyst=synthetic-key-for-offline-tests";
const string testKey="synthetic-key-for-offline-tests";
foreach (string field in new[]{"qm_keyst","qqmusic_key","musickey"})
{
    var header=QqProvider.WebLoginHeader([("qqmusic_uin","o054321"),(field,testKey),("ignored","unrelated")]);
    Check(header=="uin=054321; qm_keyst="+testKey,"QQ login alias "+field);
}
Check(QqProvider.WebLoginHeader([("uin","12345"),("qqmusic_uin","54321"),("qm_keyst",testKey)])==null,"QQ web mixed accounts");
Check(QqProvider.WebLoginHeader([("uin","12345"),("qm_keyst",testKey+"; extra=1")])==null,"QQ web malformed field");
var windowAttempt=new QqWebLoginAttempt();
Check(windowAttempt.Begin(rawCookie) && !windowAttempt.Begin(rawCookie) &&
    windowAttempt.Begin(rawCookie+"2"),"QQ repeat login ticks suppressed until change");
int priorLoginCalls=qq.Requests;
await Reject<InvalidDataException>(()=>q.ImportCookieAsync(rawCookie+"; qm_keyst="+testKey+"2",default),"QQ duplicate key conflict");
Check(priorLoginCalls==qq.Requests,"QQ ambiguous login never sent");
var saved=existing with {MusicKey=testKey};
Check(QqProvider.IsRestorable(saved) && !QqProvider.IsRestorable(null) &&
    !QqProvider.IsRestorable(saved with {MusicId=null!}) && !QqProvider.IsRestorable(saved with {MusicKey=null!}) &&
    !QqProvider.IsRestorable(saved with {MusicKey=testKey+";other"}) &&
    !QqProvider.IsRestorable(saved with {ExpiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()}),"QQ stored login validation");
if(args.Length==1)
{
    var runtime=Path.GetFullPath(args[0]);
    var ctx=System.Runtime.Loader.AssemblyLoadContext.Default;
    ctx.Resolving+=(context,name)=>{
        var file=Path.Combine(runtime,name.Name+".dll");
        return File.Exists(file)?context.LoadFromAssemblyPath(file):null;
    };
    var desktop=ctx.LoadFromAssemblyPath(Path.Combine(runtime,"HuayuanMusic.P17.Nightflight.dll"));
    var save=desktop.GetType("HuayuanPreview.CorePlaybackAdapter",true)!
        .GetMethod("SaveQqLogin",BindingFlags.Static|BindingFlags.NonPublic)!
        .CreateDelegate<Func<QqProvider,QqSession,string,string>>();
    var folder=Directory.CreateTempSubdirectory("r79-synthetic-");
    var path=Path.Combine(folder.FullName,"fixture.dpapi");
    try
    {
        Q(new {v_playlist=Array.Empty<object>()});
        var first=await q.ImportCookieAsync(rawCookie,default);
        var loginScope=save(q,first,path);
        byte[] original=File.ReadAllBytes(path);
        var decode=desktop.GetType("HuayuanPreview.CorePlaybackAdapter",true)!
            .GetMethod("DecodeQqLogin",BindingFlags.Static|BindingFlags.NonPublic)!
            .CreateDelegate<Func<byte[],QqSession?>>();
        Check(decode(original)==first,"QQ DPAPI session roundtrip");
        var corrupt=original.ToArray();
        corrupt[^1]^=1;
        await Reject<System.Security.Cryptography.CryptographicException>(()=>Task.FromResult(decode(corrupt)),"QQ altered saved file rejected");
        Check(loginScope==Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original)) &&
            !System.Text.Encoding.UTF8.GetString(original).Contains(testKey),"QQ encrypted file and queue scope");
        Q(new {v_playlist=Array.Empty<object>()});
        var second=await q.ImportCookieAsync("uin=98765; qqmusic_key="+testKey,default);
        using(var locked=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            await Reject<IOException>(()=>Task.FromResult(save(q,second,path)),"QQ locked file prevents account switch");
        Check(!q.TryAdoptLogin(second) && (await q.ProfileAsync(default)).Id==54321 &&
            File.ReadAllBytes(path).SequenceEqual(original) && folder.GetFiles().Length==1,"QQ failed save preserves prior login and removes staging file");
        Q(new {v_playlist=Array.Empty<object>()});
        var staleLogin=await q.ImportCookieAsync(rawCookie,default);
        q.SetSession(null);
        await Reject<InvalidDataException>(()=>Task.FromResult(save(q,staleLogin,path)),"QQ stale proof cannot replace saved file");
        Check(!q.HasSession && File.ReadAllBytes(path).SequenceEqual(original) && folder.GetFiles().Length==1,"QQ stale save cleanup");
    }
    finally { File.Delete(path); folder.Delete(); }
}
q.SetSession(existing);
int expired=0;
q.SessionExpired+=()=>expired++;
qq.Add(new {req_0=new {code=1000}});
await Reject<InvalidDataException>(()=>q.ImportCookieAsync(rawCookie,default),"QQ rejected candidate isolated");
Check(expired==0 && (await q.ProfileAsync(default)).Name=="prior","QQ rejected login preserves prior session");
Q(new {v_playlist=Array.Empty<object>()},()=>q.SetSession(newer));
await Reject<InvalidDataException>(()=>q.ImportCookieAsync(rawCookie,default),"QQ stale proof rejected");
Check((await q.ProfileAsync(default)).Name=="new","QQ stale proof cannot restore prior account");
Q(new {v_playlist=Array.Empty<object>()});
var proof=await q.ImportCookieAsync(rawCookie,default);
Check((await q.ProfileAsync(default)).Name=="new","QQ validation does not publish");
q.SetSession(null);
Check(!q.TryAdoptLogin(proof) && !q.HasSession,"QQ logout invalidates pending adoption");
Q(new {v_playlist=Array.Empty<object>()});
proof=await q.ImportCookieAsync(rawCookie,default);
Check(q.TryAdoptLogin(proof) && !q.TryAdoptLogin(proof) && q.HasSession,"QQ adoption single use");
qq.Add(new {req_0=new {code=1000}},()=>q.SetSession(newer));
await Reject<UnauthorizedAccessException>(()=>q.OwnPlaylistsAsync(default),"QQ stale session reply");
Check(expired==0 && (await q.ProfileAsync(default)).Name=="new","QQ old failure cannot expire new account");
n.SetSession(account);
net.Add(new {code=301},()=>n.SetSession(new NeteaseSession("changed",null)));
await Reject<UnauthorizedAccessException>(()=>n.ProfileAsync(default),"Netease stale expiry discarded");
Check(n.HasSession && net.Left==0 && qq.Left==0,"fresh session kept and no retries");
Console.WriteLine($"PASS {passed} checks, fixture transport only");

internal static class DesignTokens { public static TimeSpan ProviderUiTimeout=>TimeSpan.FromSeconds(3); }
sealed class Fixture : HttpMessageHandler
{
    readonly Queue<(string Body, Action? Hook)> responses = new();
    public int Left=>responses.Count;
    public string ExpectedAccount="123";
    public int Writes, Signed, Requests;
    public List<(int Offset,int Count)> Pages { get; } = [];
    public List<string> Actions { get; } = [];
    public Fixture(object provider)
    {
        foreach(var field in provider.GetType().GetFields(BindingFlags.Instance|BindingFlags.NonPublic)
            .Where(f=>f.FieldType==typeof(HttpClient)))
            field.SetValue(provider,new HttpClient(this,false));
        if(provider.GetType().GetField("api",BindingFlags.Instance|BindingFlags.NonPublic)==null) throw new Exception("fixture");
    }
    public void Add(object value, Action? hook=null)=>responses.Enqueue((JsonSerializer.Serialize(value),hook));
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        Requests++;
        var address=request.RequestUri!;
        var body=await request.Content!.ReadAsStringAsync(ct);
        if(body.Contains("AddSonglist") || body.Contains("DelSonglist") || address.AbsolutePath.EndsWith("/radio/like")) Writes++;
        if(address.AbsolutePath.EndsWith("/radio/like"))
        {
            var cookies=request.Headers.GetValues("Cookie").Single().Split("; ").ToHashSet();
            if(request.Method!=HttpMethod.Post || address.AbsoluteUri!="https://music.163.com/weapi/radio/like" ||
               request.Headers.GetValues("Origin").Single()!="https://music.163.com" ||
               !cookies.SetEquals(new[]{"os=pc","appver=3.1.17.204416","MUSIC_U=fixture","NMTID=synthetic","__csrf=offline"}) ||
               !body.StartsWith("params=") || !body.Contains("&encSecKey=") || body.Contains("offline"))
                throw new Exception("Netease desktop write context");
        }
        if (body.StartsWith('{'))
        {
            using var doc = JsonDocument.Parse(body);
            var req = doc.RootElement.GetProperty("req_0");
            var method = req.GetProperty("method").GetString();
            if (method is "get_song_detail_yqq" or "AddSonglist" or "DelSonglist")
            {
                var comm=doc.RootElement.GetProperty("comm");
                if (comm.GetProperty("uin").GetString()!=ExpectedAccount ||
                    comm.GetProperty("tmeLoginType").GetInt32()!=2 || body.Contains("fixture"))
                    throw new Exception("QQ favorite session binding");
            }
            var args = req.GetProperty("param");
            if (method=="CgiGetDiss") Pages.Add((args.GetProperty("song_begin").GetInt32(),args.GetProperty("song_num").GetInt32()));
            if (method == "get_song_detail_yqq" && (args.GetProperty("song_type").GetInt32() != 0 ||
                args.GetProperty("song_mid").GetString() != "mockMid")) throw new Exception("identity payload");
            if (method == "IsSongFanByMid") throw new Exception("Unexpected mobile status call");
        }
        if(body.Contains("AddSonglist") || body.Contains("DelSonglist"))
        {
            using var json=JsonDocument.Parse(body);
            var call=json.RootElement.GetProperty("req_0");
            var param=call.GetProperty("param");
            var song=param.GetProperty("v_songInfo").EnumerateArray().Single();
            if(param.EnumerateObject().Count()!=2 || param.GetProperty("dirId").GetInt32()!=201 ||
                song.GetProperty("songId").GetInt32()!=3 || song.GetProperty("songType").GetInt32()!=0)
                throw new Exception("QQ write shape");
            Actions.Add(call.GetProperty("method").GetString()!);
        }
        if(address.Query.Contains("sign=")) Signed++;
        var next=responses.Dequeue();
        next.Hook?.Invoke();
        var response=new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(next.Body)};
        if(address.AbsolutePath.EndsWith("/qrcode/client/login"))
            response.Headers.TryAddWithoutValidation("Set-Cookie",new[]{"MUSIC_U=fixture; Path=/; Secure","NMTID=synthetic; Path=/; Secure","__csrf=offline; Path=/; Secure"});
        return response;
    }
}
