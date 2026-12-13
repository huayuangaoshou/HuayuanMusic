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
var run = "p17-body-r3-entries-r73-" + Guid.NewGuid().ToString("N");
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
var hashes = new Dictionary<string,string>();
foreach(var path in new[]{a,b,renamed})
{
    using(var wav = new BinaryWriter(File.Open(path, FileMode.CreateNew)))
    {
        wav.Write("RIFF"u8); wav.Write(16036); wav.Write("WAVEfmt "u8); wav.Write(16);
        wav.Write((short)1); wav.Write((short)1); wav.Write(8000); wav.Write(16000);
        wav.Write((short)2); wav.Write((short)16); wav.Write("data"u8); wav.Write(16000);
        for(int i=0;i<8000;i++) wav.Write((short)(1000*Math.Sin(i*(path==b?0.4:0.2))));
    }
    hashes["watched/"+Path.GetFileName(path)] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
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
Check(AppDatabase.DatabasePath==Path.Combine(profile,"roaming","huayuan-music-p1.db"),"isolated SQLite");
var helper=Assembly.LoadFrom(Path.Combine(candidate,"HuayuanMusic.P17.Nightflight.dll")).GetType("HuayuanPreview.LocalFolderMaintenance",true)!;
var service=new LocalMusicLibraryService(null!,NullLogger<LocalMusicLibraryService>.Instance);
await service.InitializeAsync();
using var db=AppDatabase.CreateConnection();
object? Sql(string sql)
{
    using var cmd=db.CreateCommand();
    cmd.CommandText=sql;
    return cmd.ExecuteScalar();
}
int Id(string path)
{
    using var cmd=db.CreateCommand();
    cmd.CommandText="SELECT id FROM tracks WHERE local_path=$p";
    cmd.Parameters.AddWithValue("$p",path);
    return Convert.ToInt32(cmd.ExecuteScalar());
}
Task<Dictionary<int,bool>> Scan(params (int,string)[] known) =>
    (Task<Dictionary<int,bool>>)helper.GetMethod("RescanAsync",flags)!.Invoke(null,[service,new[]{folder},known])!;
string Members()=>Sql("SELECT group_concat(x) FROM (SELECT entry_id||'/'||track_id||'/'||position AS x FROM playlist_tracks WHERE playlist_id=901 ORDER BY position)")?.ToString()??"";
long FolderSize()=> (long)Sql("SELECT count(*) FROM playlist_tracks JOIN playlists ON playlist_id=playlists.id WHERE kind='ImportedFolder'")!;
var holding=Path.Combine(profile,"temp","held.wav");
File.Move(renamed,holding);
await Scan();
var first=Id(a);
var other=Id(b);
Check(first>0 && other>0 && first!=other && FolderSize()==2,"real folder import");
Sql($"INSERT INTO playlists(id,name,kind,created_at,updated_at) VALUES(901,'fixture','Manual','T','T'); INSERT INTO playlist_tracks(playlist_id,track_id,position,added_at) VALUES(901,{first},0,'T'),(901,{other},1,'T'),(901,{first},2,'T')");
var song = new KugouAvaloniaPlayer.ViewModels.SongItem { Name="A",LocalTrackId=first,LocalFilePath=a,LocalSourceType="LocalFile" };
LocalMusicRecordStore.SetFavorite(song,true);
LocalMusicRecordStore.RecordPlayed(song);
bool HasRecords()=>LocalMusicRecordStore.IsFavorite(song) &&
    LocalMusicRecordStore.LoadHistory().Single().LocalFilePath==a;
Check(HasRecords(),"saved local history and favorite");
var original=Members();
Check(original.Split(',').Length==3,"manual A B A");
File.Move(a,renamed);
var state=await Scan((first,a),(other,b));
Check(!state[first] && state[other] && Id(renamed)>0 && Id(renamed)!=first,"rename detected without guessing identity");
Check(Id(a)==first && Members()==original && FolderSize()==2,"entry IDs, order and duplicates unchanged");
File.Move(renamed,Path.Combine(profile,"temp","moved.wav"));
await Scan((first,a),(other,b));
Check(Members()==original && FolderSize()==1,"absent file excluded from folder only");
db.Close();
Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
db.Open();
Check(Members()==original && Id(a)==first && HasRecords(),"reopened missing track retains entries, favorite and history");
var offline=Path.Combine(media,"offline");
Directory.Move(folder,offline);
Check((await Scan((first,a),(other,b))).Count==0 && Members()==original && FolderSize()==1,"offline folder skipped");
Directory.Move(offline,folder);
File.Move(Path.Combine(profile,"temp","moved.wav"),a);
Check((await Scan((first,a),(other,b)))[first] && Id(a)==first && Members()==original && FolderSize()==2,"original path restored");
Check(HasRecords(),"original path recovers history and favorite");
Task Remove(params long[] ids)=>(Task)helper.GetMethod("RemoveExplicitlyAsync",flags)!.Invoke(null,[ids])!;
Sql($"CREATE TRIGGER fail_second BEFORE DELETE ON tracks WHEN OLD.id={other} BEGIN SELECT RAISE(ABORT,'synthetic'); END");
bool aborted=false;
try { await Remove(first,other); }
catch(Microsoft.Data.Sqlite.SqliteException ex) when(ex.SqliteErrorCode==19) { aborted=true; }
Check(aborted && Members()==original && Id(a)==first && Id(b)==other,"rollback on second deletion failure");
Sql("DROP TRIGGER fail_second");
await Remove(first);
Check(Id(a)==0 && Id(b)==other && Members()==original.Split(',')[1] && File.Exists(a),"explicit removal only, file retained");
Check(Sql("PRAGMA foreign_key_check")==null && (string?)Sql("PRAGMA integrity_check")=="ok","database integrity");
