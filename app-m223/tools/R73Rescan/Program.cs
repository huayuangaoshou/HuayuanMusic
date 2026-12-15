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
var run = "p17-body-r3-entries-r74-" + Guid.NewGuid().ToString("N");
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
// Seven batches exceed the four-batch channel even after the first read.
var bulk=Directory.CreateDirectory(Path.Combine(media,"bulk")).FullName;
for(int i=0;i<224;i++)
{
    var copy=Path.Combine(bulk,$"copy-{i:D3}.wav");
    File.Copy(a,copy);
    hashes[Path.GetRelativePath(media,copy).Replace('\\','/')]=hashes[Path.GetRelativePath(media,a).Replace('\\','/')];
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
File.Move(moved,Path.Combine(profile,"temp","witness.wav"));
await Scan();
var first=Id(a);
var other=Id(b);
Check(first>0 && other>0 && first!=other && FolderSize()==2,"real folder import");
var folderId=(long)Sql("SELECT id FROM playlists WHERE kind='ImportedFolder'")!;
string Entry(int id)=>Sql($"SELECT entry_id||'/'||added_at FROM playlist_tracks WHERE playlist_id={folderId} AND track_id={id}")?.ToString()??"";
string Order()=>Sql($"SELECT group_concat(x) FROM (SELECT track_id||'/'||position AS x FROM playlist_tracks WHERE playlist_id={folderId} ORDER BY position)")?.ToString()??"";
var entryA=Entry(first);
var entryB=Entry(other);
var initialOrder=Order();
Sql("CREATE TABLE track_changes(track_id INTEGER); CREATE TRIGGER count_updates AFTER UPDATE ON tracks BEGIN INSERT INTO track_changes VALUES(NEW.id); END");
await Scan((first,a),(other,b));
Check(entryA.Length>0 && entryB.Length>0 && Entry(first)==entryA && Entry(other)==entryB && Order()==initialOrder,"unchanged rescan preserves folder entry IDs and added times");
Check((long)Sql("SELECT COUNT(*) FROM track_changes")! == 0,"unchanged rescan writes zero track updates");
var savedTitle=(string)Sql($"SELECT title FROM tracks WHERE id={first}")!;
Sql($"UPDATE tracks SET title='fixture-stale' WHERE id={first}; DELETE FROM track_changes");
await Scan((first,a),(other,b));
Check((string?)Sql($"SELECT title FROM tracks WHERE id={first}")==savedTitle &&
    (long)Sql("SELECT COUNT(*) FROM track_changes")! == 1 &&
    (long)Sql("SELECT track_id FROM track_changes")! == first,"only stale tag repaired despite unchanged file size and time");
Sql("DELETE FROM track_changes");
File.SetLastWriteTimeUtc(b,File.GetLastWriteTimeUtc(b).AddSeconds(-10));
await Scan((first,a),(other,b));
Check((long)Sql("SELECT COUNT(*) FROM track_changes")! == 1 &&
    (long)Sql("SELECT track_id FROM track_changes")! == other && Entry(other)==entryB,"timestamp-only delta keeps membership");
Sql("DROP TRIGGER count_updates; DROP TABLE track_changes");
Sql($"UPDATE playlist_tracks SET position=position+10 WHERE playlist_id={folderId}");
Sql($"UPDATE playlist_tracks SET position=11-position WHERE playlist_id={folderId}");
var displaced=Order();
Check(displaced!=initialOrder,"fixture reversed two occupied positions");
Sql($"CREATE TRIGGER block_position BEFORE UPDATE ON playlist_tracks WHEN OLD.playlist_id={folderId} AND NEW.position=1 BEGIN SELECT RAISE(ABORT,'fixture'); END");
bool interrupted=false;
try { await Scan((first,a),(other,b)); }
catch(Microsoft.Data.Sqlite.SqliteException ex) when(ex.SqliteErrorCode==19) { interrupted=true; }
Check(interrupted && Order()==displaced && Entry(first)==entryA && Entry(other)==entryB,"position failure rolls back all folder entries");
Sql("DROP TRIGGER block_position");
await Scan((first,a),(other,b));
Check(Order()==initialOrder && Entry(first)==entryA && Entry(other)==entryB,"repair positions without replacing entries");
Sql($"INSERT INTO playlists(id,name,kind,created_at,updated_at) VALUES(901,'fixture','Manual','T','T'); INSERT INTO playlist_tracks(playlist_id,track_id,position,added_at) VALUES(901,{first},0,'T'),(901,{other},1,'T'),(901,{first},2,'T')");
var song = new KugouAvaloniaPlayer.ViewModels.SongItem { Name="A",LocalTrackId=first,LocalFilePath=a,LocalSourceType="LocalFile" };
// Isolate the candidate's automatic-play predicate without mounting providers or opening an audio device.
var adapterType=helper.Assembly.GetType("HuayuanPreview.CorePlaybackAdapter",true)!;
var adapter=System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(adapterType);
const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic;
void Seed(string name,object value)=>adapterType.GetField(name,instance)!.SetValue(adapter,value);
var missing=new HashSet<string>();
var unavailable=new Dictionary<string,string>();
Seed("idsByPath",new Dictionary<string,int>{{a,first},{b,other}});
Seed("providerTrackKeys",new Dictionary<int,string>());
Seed("deferredDesktopIds",new HashSet<int>());
Seed("missingLocal",missing);
Seed("unavailable",unavailable);
bool CanPlay(KugouAvaloniaPlayer.ViewModels.SongItem item)=>
    (bool)adapterType.GetMethod("CanPlayAutomatically",instance)!.Invoke(adapter,[item])!;
var secondSong=new KugouAvaloniaPlayer.ViewModels.SongItem { LocalTrackId=other,LocalFilePath=b,LocalSourceType="LocalFile" };
Check(CanPlay(song),"available file eligible for automatic play");
missing.Add("local:"+first);
Check(!CanPlay(song) && !CanPlay(song.NewQueueEntry()) && CanPlay(secondSong),"skip all missing occurrences but allow next song");
missing.Clear();
unavailable["local:"+first]="fixture";
Check(!CanPlay(song),"other playback failures still block automatic play");
unavailable.Clear();
Check(CanPlay(song),"recovered song eligible again");
LocalMusicRecordStore.SetFavorite(song,true);
LocalMusicRecordStore.RecordPlayed(song);
bool HasRecords()=>LocalMusicRecordStore.IsFavorite(song) &&
    LocalMusicRecordStore.LoadHistory().Single().LocalFilePath==a;
Check(HasRecords(),"saved local history and favorite");
var original=Members();
Check(original.Split(',').Length==3,"manual A B A");
var cache=new PlaybackQueueCacheService(NullLogger<PlaybackQueueCacheService>.Instance);
var one=song.NewQueueEntry();
var two=song.NewQueueEntry();
cache.Save([one,two],two,[two,one]);
bool QueueAt(string path)
{
    var saved=cache.Load();
    return saved!=null && saved.CurrentSongKey==two.QueueEntryId.ToString("D") &&
        saved.Songs.Select(x=>x.QueueEntryId).SequenceEqual(new[]{one.QueueEntryId,two.QueueEntryId}) &&
        saved.OriginalSongs.Select(x=>x.QueueEntryId).SequenceEqual(new[]{two.QueueEntryId,one.QueueEntryId}) &&
        saved.Songs.Concat(saved.OriginalSongs).All(x=>x.LocalFilePath==path && x.LocalTrackId==first);
}
bool RecordsAt(string path)=> LocalMusicRecordStore.LoadFavorites().Single().LocalFilePath==path &&
    LocalMusicRecordStore.LoadHistory().Single().LocalFilePath==path;
Check(QueueAt(a),"initial duplicate queue");
File.Move(a,renamed);
Sql("CREATE TRIGGER reject_history BEFORE UPDATE ON kv_store WHEN OLD.key='history' BEGIN SELECT RAISE(ABORT,'synthetic'); END");
bool failed=false;
try { await Scan((first,a),(other,b)); }
catch(Microsoft.Data.Sqlite.SqliteException ex) when(ex.SqliteErrorCode==19) { failed=true; }
Check(failed && Id(a)==first && Id(renamed)==0 && Members()==original && HasRecords(),"rollback when history migration fails");
Sql("DROP TRIGGER reject_history");
await Scan((first,a),(other,b));
Check(Id(a)==0 && Id(renamed)==first && Members()==original && FolderSize()==2,"rename keeps track and manual entry IDs");
Check(Entry(first)==entryA && Entry(other)==entryB,"rename keeps folder entries and added times");
Check(RecordsAt(renamed) && QueueAt(renamed),"rename migrates records and both queue orders");
var live = song.NewQueueEntry();
var occurrence = live.QueueEntryId;
typeof(KugouAvaloniaPlayer.ViewModels.SongItem).GetMethod("RefreshLocalPath",BindingFlags.Instance|BindingFlags.NonPublic)!
    .Invoke(live,[new KugouAvaloniaPlayer.ViewModels.SongItem { LocalTrackId=first, LocalSourceType="LocalFile",LocalFilePath=renamed }]);
Check(live.LocalFilePath==renamed && live.QueueEntryId==occurrence,"live queue path preserves occurrence");
File.Move(renamed,moved);
await Scan((first,renamed),(other,b));
Check(Entry(first)==entryA && Entry(other)==entryB,"subfolder move retains both folder entries");
Check(Id(moved)==first && Members()==original && RecordsAt(moved) && QueueAt(moved),"move to subfolder");
File.Move(moved,a);
await Scan((first,moved),(other,b));
Check(Id(a)==first && HasRecords() && QueueAt(a),"move back");
File.Move(a,Path.Combine(profile,"temp","moved.wav"));
File.Move(holding,renamed);
var state=await Scan((first,a),(other,b));
Check(!state[first] && state[other] && Id(renamed)>0 && Id(renamed)!=first,"identical bytes in another file do not match");
Check(Id(a)==first && Members()==original && FolderSize()==2 && HasRecords(),"absent original retains identity and records");
File.Move(renamed,holding);
await Scan((first,a),(other,b));
Check(Entry(first)=="" && Entry(other)==entryB && Order()==other+"/0","missing song only removes its own folder entry");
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
Check(Entry(first)!="" && Entry(first)!=entryA && Entry(other)==entryB,"returning song gets a new membership without disturbing others");
Task Remove(params long[] ids)=>(Task)helper.GetMethod("RemoveExplicitlyAsync",flags)!.Invoke(null,[ids])!;
Sql($"CREATE TRIGGER fail_second BEFORE DELETE ON tracks WHEN OLD.id={other} BEGIN SELECT RAISE(ABORT,'synthetic'); END");
bool aborted=false;
try { await Remove(first,other); }
catch(Microsoft.Data.Sqlite.SqliteException ex) when(ex.SqliteErrorCode==19) { aborted=true; }
Check(aborted && Members()==original && Id(a)==first && Id(b)==other,"rollback on second deletion failure");
Sql("DROP TRIGGER fail_second");
var copyId=Id(renamed);
Sql($"UPDATE local_file_identity SET identity_key=(SELECT identity_key FROM local_file_identity WHERE track_id={first}) WHERE track_id={copyId}");
File.Move(a,moved);
await Scan((first,a),(other,b));
Check(Id(moved)!=first && Id(moved)!=copyId && Id(a)==first && HasRecords() && Members()==original,"ambiguous identity leaves records intact");
File.Move(moved,a);
await Remove(first);
Check(Id(a)==0 && Id(b)==other && Members()==original.Split(',')[1] && File.Exists(a),"explicit removal only, file retained");
var priorCount=(long)Sql("SELECT COUNT(*) FROM tracks")!;
Sql("CREATE TRIGGER block_bulk BEFORE INSERT ON tracks BEGIN SELECT RAISE(ABORT,'bulk-fault'); END");
bool bulkFailed=false;
try { await service.ImportFolderAsync(bulk).WaitAsync(TimeSpan.FromSeconds(20)); }
catch(Microsoft.Data.Sqlite.SqliteException ex) when(ex.SqliteErrorCode==19 && ex.Message.Contains("bulk-fault")) { bulkFailed=true; }
Check(bulkFailed && (long)Sql("SELECT COUNT(*) FROM tracks")! == priorCount,"bulk reader failure propagated and transaction rolled back");
Sql("DROP TRIGGER block_bulk");
await service.ImportFolderAsync(bulk).WaitAsync(TimeSpan.FromSeconds(30));
Check((long)Sql("SELECT COUNT(*) FROM tracks")! == priorCount+224,"immediate retry keeps 224 independent same-byte copies");
Sql("CREATE TRIGGER reject_rewrite BEFORE UPDATE ON tracks BEGIN SELECT RAISE(ABORT,'unexpected rewrite'); END");
await service.ImportFolderAsync(bulk).WaitAsync(TimeSpan.FromSeconds(30));
Sql("DROP TRIGGER reject_rewrite");
Check((long)Sql("SELECT COUNT(*) FROM tracks")! == priorCount+224,"seven batches unchanged without track rewrites");
Check(Sql("PRAGMA foreign_key_check")==null && (string?)Sql("PRAGMA integrity_check")=="ok","database integrity");
