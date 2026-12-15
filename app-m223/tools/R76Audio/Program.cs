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
    const int switches=500;
    for(int i=0;i<switches;i++)
    {
        var count=new Counter();
        owners.Add(count);
        if(!dual.Load(new MemoryStream(wav),wav.Length,"track"+i,count))throw new Exception("switch failed");
        dual.Play();
        dual.SetPosition(TimeSpan.FromMilliseconds(100+i%20*50));
        if(i%10==0)
        {
            dual.Pause();
            if(!dual.IsPaused || dual.SetOutputDevice(int.MaxValue) || !dual.IsPaused)
                throw new Exception("paused device rejection");
            dual.Play();
        }
        if(dual.ActiveSource!="track"+i || !dual.IsPlaying || count.Count!=0)
            throw new Exception("wrong active deck "+i);
    }
    Check(dual.IsPlaying && owners.Take(switches-1).All(x=>x.Count==1),"500 rapid changes with seeks and 50 paused device rejections");
    var invalid=new Counter();
    Check(!dual.PrepareNext(new MemoryStream([1,2,3]),3,"invalid",invalid) && invalid.Count==1 && dual.IsPlaying,
        "bad preparation keeps active deck");
    Check(dual.PrepareNext(new MemoryStream(wav),wav.Length,"standby"),"standby prepared");
    Check(!dual.SetOutputDevice(int.MaxValue) && dual.IsPlaying && dual.HasPreparedTrack,"reject unavailable output");
    Check(dual.SetOutputDevice(Bass.DefaultDevice) && dual.IsPlaying,"default output retained");
    dual.Stop();
    Check(dual.IsStopped && !dual.HasPreparedTrack && owners.All(x=>x.Count==1),"both decks stopped");
    using(var mix=new DualTrackAudioPlayer())
    {
        var outgoing=new Counter();
        var incoming=new Counter();
        mix.SetVolume(0);
        Check(mix.Load(new MemoryStream(wav),wav.Length,"out",outgoing),"outgoing silent deck");
        mix.Play();
        Check(mix.PrepareNext(new MemoryStream(wav),wav.Length,"in",incoming) &&
            mix.StartCrossfade(TransitionProfile.Default with {OverlapSec=.65,ReleaseSec=.55}),"start native crossfade");
        Check(SpinWait.SpinUntil(()=>mix.CrossfadeProgress>.04f,1200),"crossfade advances");
        mix.Pause();
        var progress=mix.CrossfadeProgress;
        var position=mix.GetPosition();
        int Channel(string name)=>Read<int>((SimpleAudioPlayer)typeof(DualTrackAudioPlayer)
            .GetField(name,flags)!.GetValue(mix)!,"Stream");
        var input=Channel("_activeDeck");
        var output=Channel("_fadingDeck");
        long Decoded(int id)=>Bass.ChannelGetPosition(id,PositionFlags.Decode);
        var inBytes=Decoded(input);
        var outBytes=Decoded(output);
        Thread.Sleep(200);
        var settled=mix.GetPosition();
        Check(!mix.SetOutputDevice(int.MaxValue) && mix.IsPaused,"invalid device preserves paused mix");
        Check(mix.SetOutputDevice(Bass.DefaultDevice) && mix.IsPaused && mix.LastErrorDetail==null,
            "successful output selection clears old error");
        Thread.Sleep(1250);
        Console.WriteLine($"mix output_ms={position.TotalMilliseconds:F1}/{settled.TotalMilliseconds:F1}/{mix.GetPosition().TotalMilliseconds:F1} decode_bytes={inBytes}/{Decoded(input)} {outBytes}/{Decoded(output)}");
        Check(inBytes>=0 && outBytes>=0 && Decoded(input)==inBytes && Decoded(output)==outBytes,
            "both native decode positions frozen from pause");
        Console.WriteLine($"mix paused={mix.IsPaused} active={mix.IsCrossfading} progress={progress:F4}/{mix.CrossfadeProgress:F4} position={position.TotalMilliseconds:F1}/{mix.GetPosition().TotalMilliseconds:F1} released={outgoing.Count}");
        Check(mix.IsPaused && mix.IsCrossfading && mix.CrossfadeProgress==progress &&
            Math.Abs((settled-mix.GetPosition()).TotalMilliseconds)<20 && outgoing.Count==0,
            "pause longer than overlap freezes crossfade and keeps both streams");
        mix.Play();
        Check(SpinWait.SpinUntil(()=>mix.CrossfadeProgress>progress,600),"resume continues the same mix");
        Check(SpinWait.SpinUntil(()=>!mix.IsCrossfading && outgoing.Count==1,2500) &&
            mix.IsPlaying && incoming.Count==0,"release outgoing only after resumed transition");
        mix.Stop();
        Check(incoming.Count==1 && outgoing.Count==1,"release each mix owner once");
    }
    using(var gain=new DualTrackAudioPlayer())
    {
        gain.SetVolume(.6f);
        Check(gain.Load(new MemoryStream(wav),wav.Length,"gain"),"silent gain fixture");
        gain.Play();
        bool At(float expected)=>Math.Abs(gain.GetVolume()-expected)<.002f;
        Check(At(.36f),"user volume on loaded deck");
        gain.SetTrackFade(.5f);
        Check(At(.09f),"temporary ramp scales output");
        gain.SetVolume(.4f);
        Check(At(.04f),"volume change during fade");
        gain.SetTrackFade(1);
        Check(At(.16f),"fade completion honors latest volume");
        gain.SetTrackFade(0);
        Check(gain.Load(new MemoryStream(wav),wav.Length,"replacement") && At(0),"replacement inherits silent ramp");
        gain.Play();
        gain.SetVolume(0);
        for(int i=1;i<=10;i++) gain.SetTrackFade(i/10f);
        Check(At(0),"mute survives all incoming fade steps");
        gain.SetVolume(.3f);
        gain.SetTrackFade(2);
        Check(At(.09f),"gain bounded by user volume");
        gain.SetTrackFade(-1);
        Check(At(0),"negative ramp clamped");
        gain.SetTrackFade(1);
        gain.SetVolume(0);
        Check(gain.PrepareNext(new MemoryStream(wav),wav.Length,"paused") &&
            gain.StartCrossfade(TransitionProfile.Default),"second native crossfade");
        gain.Pause();
        gain.Stop();
        Check(!gain.IsCrossfading && gain.IsStopped && gain.CrossfadeProgress==0,"stop cancels paused mix");
        Check(gain.Load(new MemoryStream(wav),wav.Length,"after-stop"),"load after paused abort");
        gain.Play();
        Thread.Sleep(150);
        Check(gain.IsPlaying && At(0) && gain.ActiveSource=="after-stop","cancelled transition cannot alter replacement");
    }
    using(var tail=new DualTrackAudioPlayer())
    {
        tail.SetVolume(0);
        if(!tail.Load(new MemoryStream(shortWave),shortWave.Length,"ending")) throw new Exception("tail fixture");
        tail.Play();
        Check(tail.PrepareNext(new MemoryStream(wav),wav.Length,"incoming") &&
            tail.StartCrossfade(TransitionProfile.Default with {ReleaseSec=1.5}),"release tail fixture");
        var endedDeck=(SimpleAudioPlayer)typeof(DualTrackAudioPlayer).GetField("_fadingDeck",flags)!.GetValue(tail)!;
        var reached=SpinWait.SpinUntil(()=>endedDeck.IsStopped,2200);
        Console.WriteLine($"tail ended={reached} mix={tail.IsCrossfading} position_ms={endedDeck.GetPosition().TotalMilliseconds:F1}");
        Check(reached && tail.IsCrossfading,"outgoing reaches EOF before mix ends");
        tail.Pause();
        tail.Play();
        Check(tail.IsPlaying && endedDeck.IsStopped && tail.IsCrossfading,"resume never restarts ended outgoing deck");
        tail.Stop();
    }
    using(var seek=new DualTrackAudioPlayer())
    {
        seek.SetVolume(0);
        if(!seek.Load(new MemoryStream(wav),wav.Length,"seek"))throw new Exception("seek fixture");
        seek.SetPosition(TimeSpan.FromSeconds(2.8));
        var initial=seek.GetPosition().TotalSeconds;
        seek.Play();
        Thread.Sleep(100);
        Console.WriteLine($"seek initial={initial:F3} played={seek.GetPosition().TotalSeconds:F3} duration={seek.GetDuration().TotalSeconds:F3}");
        Check(initial>=2.7 && (seek.GetPosition().TotalSeconds>=2.7 || seek.IsStopped),"seek near end before playback");
        Check(SpinWait.SpinUntil(()=>seek.IsStopped,1200),"near end seek finishes promptly");
        seek.Stop();
    }
    using(var sequential=new DualTrackAudioPlayer())
    {
        sequential.SetVolume(0);
        var once=new Counter();
        Check(sequential.Load(new SequentialWave(wav),wav.Length,"sequential",once),"nonseekable input retains buffered playback");
        sequential.Play();
        Check(SpinWait.SpinUntil(()=>sequential.GetPosition().TotalMilliseconds>40,2000),"buffered stream advances");
        sequential.Stop();
        Check(once.Count==1,"nonseekable owner released once");
    }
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
sealed class SequentialWave(byte[] content):MemoryStream(content)
{
    public override bool CanSeek=>false;
    public override long Seek(long offset, SeekOrigin loc)=>throw new NotSupportedException();
}
sealed class Counter:IDisposable {public int Count;public void Dispose()=>Interlocked.Increment(ref Count);}
sealed class ThrowOnClose:MemoryStream
{
    public ThrowOnClose():base([1,2,3]) {}
    public ThrowOnClose(byte[] bytes):base(bytes) {}
    protected override void Dispose(bool disposing){base.Dispose(disposing);throw new IOException("synthetic");}
}
