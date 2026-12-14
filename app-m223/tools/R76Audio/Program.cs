using ManagedBass;
using SimpleAudio;
using System.Reflection;

var failures = 0;
var checks = 0;
void Check(bool ok,string name)
{
    checks++;
    if (!ok) failures++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}");
}
static byte[] Silence(int seconds)
{
    using var s=new MemoryStream();
    using var w=new BinaryWriter(s);
    var size=44100*2*seconds;
    w.Write("RIFF"u8);w.Write(size+36);w.Write("WAVEfmt "u8);w.Write(16);
    w.Write((short)1);w.Write((short)1);w.Write(44100);w.Write(88200);
    w.Write((short)2);w.Write((short)16);w.Write("data"u8);w.Write(size);w.Write(new byte[size]);
    return s.ToArray();
}
const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
static T Read<T>(SimpleAudioPlayer player,string name)=>
    (T)typeof(SimpleAudioPlayer).GetProperty(name,flags)!.GetValue(player)!;
var wav=Silence(3);
try
{
    SimpleAudioPlayer.Initialize();
    using var player = new SimpleAudioPlayer();
    int ended=0;
    player.PlaybackEnded+=()=>Interlocked.Increment(ref ended);
    var owner=new Counter();
    Check(player.Load(new MemoryStream(wav),wav.Length,"synthetic",owner),"native WAV load");
    var old=Read<SyncProcedure>(player,"EndSyncProc");
    int first=Read<int>(player,"Stream");
    player.SetVolume(0);
    player.Play();
    Check(SpinWait.SpinUntil(()=>player.GetPosition().TotalSeconds>0.04,2500),"native progress");
    player.Pause();
    Check(player.IsPaused,"pause");
    player.SetPosition(TimeSpan.FromSeconds(1));
    player.Play();
    Check(player.IsPlaying && player.GetPosition().TotalSeconds>=0.9,"resume and seek");
    Check(player.Load(new MemoryStream(wav),wav.Length,"second") && owner.Count==1,"replacement releases owner once");
    old(0,first,0,IntPtr.Zero);
    old(0,Read<int>(player,"Stream"),0,IntPtr.Zero);
    Check(ended==0,"late callback and simulated handle reuse ignored");
    player.Stop();
    player.Stop();
    Check(player.IsStopped && owner.Count==1,"stop idempotent");
    var failureOwner=new Counter();
    try {player.Load(new ThrowOnClose(),3,"synthetic-invalid",failureOwner);}
    catch(IOException) { }
    Check(failureOwner.Count==1,"throwing stream releases owner");
    var shortWave=Silence(1);
    ended=0;
    Check(player.Load(new MemoryStream(shortWave),shortWave.Length,"natural"),"recover after invalid media");
    player.SetVolume(0);
    player.Play();
    Check(SpinWait.SpinUntil(()=>Volatile.Read(ref ended)==1,3000),"native end still delivered");
    player.Stop();
    var parallelOwners=Enumerable.Range(0,8).Select(_=>new Counter()).ToArray();
    Parallel.ForEach(parallelOwners,item=>
    {
        if (!player.Load(new MemoryStream(wav),wav.Length,"parallel",item)) throw new Exception("load");
    });
    player.Stop();
    Check(parallelOwners.All(item=>item.Count==1),"concurrent replacements release all owners");
    var owners=new List<Counter>();
    using var dual=new DualTrackAudioPlayer();
    dual.SetVolume(0);
    for(int i=0;i<16;i++)
    {
        var count=new Counter();
        owners.Add(count);
        if(!dual.Load(new MemoryStream(wav),wav.Length,"track"+i,count))throw new Exception("switch failed");
        dual.Play();
    }
    Check(dual.IsPlaying && owners.Take(15).All(x=>x.Count==1),"16 rapid changes");
    var invalid=new Counter();
    Check(!dual.PrepareNext(new MemoryStream([1,2,3]),3,"invalid",invalid) && invalid.Count==1 && dual.IsPlaying,
        "bad preparation keeps active deck");
    Check(dual.PrepareNext(new MemoryStream(wav),wav.Length,"standby"),"standby prepared");
    Check(!dual.SetOutputDevice(int.MaxValue) && dual.IsPlaying && dual.HasPreparedTrack,"reject unavailable output");
    Check(dual.SetOutputDevice(Bass.DefaultDevice) && dual.IsPlaying,"default output retained");
    dual.Stop();
    Check(dual.IsStopped && !dual.HasPreparedTrack && owners.All(x=>x.Count==1),"both decks stopped");
    var activeOwner=new Counter();
    var nextOwner=new Counter();
    var failingDeck=new DualTrackAudioPlayer();
    Check(failingDeck.Load(new MemoryStream(wav),wav.Length,"active",activeOwner) &&
        failingDeck.PrepareNext(new ThrowOnClose(wav),wav.Length,"prepared",nextOwner),"two decks for cleanup fault");
    try { failingDeck.Dispose(); } catch(IOException) {}
    Check(activeOwner.Count==1 && nextOwner.Count==1,"dispose both decks after close exception");
    var stopOwner=new Counter();
    using var stopFault = new DualTrackAudioPlayer();
    if (!stopFault.PrepareNext(new ThrowOnClose(wav),wav.Length,"prepared",stopOwner))
        throw new Exception("stop fixture");
    try { stopFault.Stop(); } catch(IOException) {}
    Check(!stopFault.HasPreparedTrack && stopFault.IsStopped && stopOwner.Count==1,"stop clears prepared state on failure");
    var longWave=Silence(8);
    var cutoff=new PlaybackCutoff(CancellationToken.None,false);
    var boundedOwner=new Counter();
    Check(dual.Load(new MemoryStream(longWave),longWave.Length,"synthetic-cutoff",boundedOwner)
        && dual.PlayWithCutoff(cutoff),"synthetic bounded playback");
    var result=cutoff.Completion.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
    Console.WriteLine($"cutoff_ms={result.Milliseconds:F1}");
    Check(result.NativeStopped && result.Milliseconds is > 0 and <=6000 && boundedOwner.Count==1 && dual.IsStopped,
        "native cutoff and owner release");
}
finally
{
    SimpleAudioPlayer.Free();
    bool open=false;
    for(int i=1;Bass.GetDeviceInfo(i,out var info);i++) open|=info.IsInitialized;
    Check(!open,"BASS devices released");
}
Console.WriteLine($"checks={checks} failures={failures}");
return failures==0?0:1;
sealed class Counter:IDisposable {public int Count;public void Dispose()=>Interlocked.Increment(ref Count);}
sealed class ThrowOnClose:MemoryStream
{
    public ThrowOnClose():base([1,2,3]) {}
    public ThrowOnClose(byte[] bytes):base(bytes) {}
    protected override void Dispose(bool disposing){base.Dispose(disposing);throw new IOException("synthetic");}
}
