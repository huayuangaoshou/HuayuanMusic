using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KugouAvaloniaPlayer.Services;
using Microsoft.Extensions.Logging.Abstractions;

var candidate = Path.GetFullPath(args.Single());
AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    var file = Path.Combine(candidate, name.Name + ".dll");
    return File.Exists(file) ? ctx.LoadFromAssemblyPath(file) : null;
};
var run = "p17-body-r3-entries-r83-" + Guid.NewGuid().ToString("N");
var work = Path.Combine(AppContext.BaseDirectory, "profiles-auth");
var profile = Path.Combine(work, "profiles", run);
var media = Path.Combine(profile,"media");
var folder = Path.Combine(media,"watched");
Directory.CreateDirectory(folder);
Directory.CreateDirectory(Path.Combine(work,"authorizations"));
File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"PREVIEW_ONLY"),"synthetic");
var a = Path.Combine(folder,"A.wav");
var b = Path.Combine(folder,"B.wav");
var renamed = Path.Combine(folder,"renamed.wav");
var nested = Directory.CreateDirectory(Path.Combine(folder,"nested")).FullName;
var moved = Path.Combine(nested,"A.wav");
var hashes = new Dictionary<string,string>();
foreach(var path in new[]{a,b,renamed,moved})
{
    using(var wav = new BinaryWriter(File.Open(path, FileMode.CreateNew)))
    {
        wav.Write("RIFF"u8); wav.Write(16036); wav.Write("WAVEfmt "u8); wav.Write(16);
        wav.Write((short)1); wav.Write((short)1); wav.Write(8000); wav.Write(16000);
        wav.Write((short)2); wav.Write((short)16); wav.Write("data"u8); wav.Write(16000);
        for(int i=0;i<8000;i++) wav.Write((short)(1000*Math.Sin(i*(path==b?0.4:0.2))));
    }
    hashes[Path.GetRelativePath(media,path).Replace('\\','/')] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
void Write(string name, string content)
{
    var path=Path.Combine(folder,name);
    File.WriteAllText(path,content);
    hashes[Path.GetRelativePath(media,path).Replace('\\','/')] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
Write("A.wav.lrc","[offset:+250]\n[00:01.00]<00:01.00>One <00:01.40>two\n[00:01.00]<00:01.00>译<00:01.60>文\n[00:02.00]next");
Write("A.lrc","[00:00]wrong priority");
Write("B.lrc","[00:00.00]<0,300>新<300,400>歌\n[00:01]end\n[OFFSET:-100]");
Write("renamed live.lrc","[00:00]wrong substring");
Write("Artist - renamed.lrc","[00:00]ambiguous");
Write("Other - renamed.lrc","[00:00]ambiguous");
Write("nested/Singer - A.lrc","[00:01.1]unique");
Write("slow.lrc",new string(' ',200000)+"\n[00:00]late");
File.Copy(a,Path.Combine(folder,"slow.wav"));
hashes["watched/slow.wav"]=hashes["watched/A.wav"];
var token = Guid.NewGuid().ToString("N");
var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
File.WriteAllText(Path.Combine(work,"authorizations",run+".json"),
    JsonSerializer.Serialize(new {Name=run,TicketHash=hash,Media=hashes,Fault=false,Gui=false,Import=true}));
File.WriteAllText(Path.Combine(profile,"OFFLINE_PROFILE_V1"),run+"\n"+hash);
const BindingFlags flags = BindingFlags.Static|BindingFlags.NonPublic;
var isolation = typeof(LocalMusicLibraryService).Assembly.GetType("KugouAvaloniaPlayer.Services.Startup.OfflineStartupProfile",true)!;
using var lease=(IDisposable)isolation.GetMethod("Install",flags)!.Invoke(null,[run,token])!;
int passed=0;
void Check(bool ok,string label)
{
    if(!ok) throw new Exception(label);
    Console.WriteLine($"PASS {++passed} {label}");
}
var service=new LyricsService(null!,NullLogger<LyricsService>.Instance);
var app=Assembly.LoadFrom(Path.Combine(candidate,"HuayuanMusic.P17.Nightflight.dll"));
var core=app.GetType("HuayuanPreview.CoreLyric",true)!;
await service.LoadLocalLyricsAsync(a);
Check(service.RenderLyricLines.Count==2 && service.LyricLines.Count==2,"audio extension sidecar wins");
var first=service.RenderLyricLines[0];
Check(first.Text=="One two" && first.Translation=="译文","translation preserved");
Check(first.Start.TotalMilliseconds==750 && first.Duration.TotalMilliseconds==1000,"positive offset advances line");
Check(first.Words.Count==2 && first.Words[0].Start.TotalMilliseconds==750 &&
    first.Words[1].Start.TotalMilliseconds==1150 && first.Words[1].Duration.TotalMilliseconds==600,"absolute word boundaries");
Check(first.TranslationWords.Count==2 && first.TranslationWords[1].Start.TotalMilliseconds==1350 &&
    first.TranslationWords[1].Duration.TotalMilliseconds==400,"translation offset and final duration");
var merge=app.GetType("HuayuanPreview.R2.R2ShellView",true)!.GetMethod("MergeTranslations",flags)!
    .CreateDelegate<Func<AvaloniaLyrics.LyricLine[],AvaloniaLyrics.LyricLine[],AvaloniaLyrics.LyricLine[]>>();
var merged=merge([first,service.RenderLyricLines[1]],[new AvaloniaLyrics.LyricLine{Start=first.Start,Text="translated",Words=first.TranslationWords}]);
Check(ReferenceEquals(merged[0].Words,first.Words) && merged[0].Duration==first.Duration &&
    merged[0].TranslationWords.Count==2 && merged[0].Translation=="translated" &&
    ReferenceEquals(merged[1],service.RenderLyricLines[1]),"separate translation merge preserves timed data");
var snapshot=core.GetMethod("FromRender",flags)!.Invoke(null,[first])!;
Check(ReferenceEquals(first,core.GetProperty("RenderLine",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(snapshot)),"snapshot retains timed rendering data");
var width=app.GetType("HuayuanPreview.R2.DesktopLyricLine",true)!.GetMethod("GetSungWidth",flags)!;
double Progress(double pos)=>(double)width.Invoke(null,[new[]{(.75,1.15,0d,40d),(1.15,1.75,40d,100d)},pos,0d])!;
Check(Progress(.7)==0 && Math.Abs(Progress(1.45)-70)<.01 && Math.Abs(Progress(.95)-20)<.01 && Progress(2)==100,"forward and backward word seek");
var sample=width.DeclaringType!.GetMethod("SampleWords",flags)!;
(double Width,double Left,double Right,double Lift) Motion(double pos,double amplitude=2) =>
    ((double,double,double,double))sample.Invoke(null,[new[]{(1d,2d,0d,32d),(2.5,2.56,32d,70d)},pos,0d,amplitude])!;
Check(Motion(1.5)==(16d,0d,32d,2d),"word peak follows playback timestamp");
Check(Motion(1).Lift==0 && Motion(2).Lift==0 && Motion(2.2).Width==32,"word lift settles in silence");
Check(Motion(2.53).Lift==0 && Motion(2.53).Width>32,"fast syllables sweep without bouncing");
Check(Motion(1.5,0).Lift==0 && Motion(1.5,0).Width==16,"reduced motion keeps highlight");
Check(Motion(1.25).Lift==Motion(1.75).Lift && Motion(1.25).Width==8,"backward seek resamples motion");
var line=service.SyncLyrics(1750);
Check(line?.Content=="next" && service.CurrentLyricIndex==1,"exact next line boundary");
Check(service.SyncLyrics(1749)?.Content=="One two" && line?.IsActive==false,"one millisecond backward seek");
await service.LoadLocalLyricsAsync(a);
Check(service.RenderLyricLines[0].Words[1].Start.TotalMilliseconds==1150,"reloading cache does not double shift");
await service.LoadLocalLyricsAsync(b);
var relative=service.RenderLyricLines[0];
Check(relative.Start.TotalMilliseconds==100 && relative.Words.Count==2 &&
    relative.Words[1].Start.TotalMilliseconds==400 && relative.Words[1].Duration.TotalMilliseconds==400,"negative offset delays relative words");
await service.LoadLocalLyricsAsync(renamed);
Check(service.LyricLines.Count==0 && service.CurrentLyricIndex==-1,"ambiguous sidecars leave no stale lyrics");
await service.LoadLocalLyricsAsync(moved);
Check(service.LyricLines.Single().Content=="unique","unique artist title fallback");
var held=new DelayedContext();
var prior=SynchronizationContext.Current;
Task slow;
try
{
    SynchronizationContext.SetSynchronizationContext(held);
    slow=service.LoadLocalLyricsAsync(Path.Combine(folder,"slow.wav"));
}
finally { SynchronizationContext.SetSynchronizationContext(prior); }
Check(!slow.IsCompleted,"older read held before publication");
await service.LoadLocalLyricsAsync(b);
while(!slow.IsCompleted)
{
    if(held.Work.TryTake(out var action,3000)) action();
    else if(!slow.IsCompleted) throw new TimeoutException();
}
await slow;
Check(service.RenderLyricLines.Count==2 && service.RenderLyricLines[0].Text=="新歌","late read discarded after switch");
var active=service.SyncLyrics(200);
service.Clear();
Check(active?.IsActive==false && service.RenderLyricLines.Count==0 && service.SyncLyrics(0)==null,"clear resets both views");
sealed class DelayedContext : SynchronizationContext
{
    internal readonly System.Collections.Concurrent.BlockingCollection<Action> Work = new();
    public override void Post(SendOrPostCallback callback, object? state)=>Work.Add(()=>callback(state));
}
