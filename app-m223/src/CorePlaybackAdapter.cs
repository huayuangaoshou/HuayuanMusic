using System.ComponentModel;
using System.Collections.Specialized;
using Avalonia.Threading;
using KugouAvaloniaPlayer.Services;
using KugouAvaloniaPlayer.Services.Startup;
using KugouAvaloniaPlayer.ViewModels;
namespace HuayuanPreview;
public sealed record CoreTrack(int Id,string Key,string Title,string Artist,string Album,double Duration,string? Cover);
public sealed record CoreLyric(string Text,double StartMilliseconds,string? Translation=null)
{
 private AvaloniaLyrics.LyricLine? rendered;
 internal AvaloniaLyrics.LyricLine RenderLine => rendered ?? new()
 {
  Text=Text, Start=TimeSpan.FromMilliseconds(StartMilliseconds), Translation=Translation
 };
 internal static CoreLyric FromRender(AvaloniaLyrics.LyricLine line) =>
  new(line.Text,line.Start.TotalMilliseconds,line.Translation) { rendered=line };
}
public sealed record CoreList(string Name,int[] SongIds,long Id=0,long[]? EntryIds=null,bool IsCustom=false);
public sealed record CoreQueueEntry(Guid EntryId,int TrackId);
public sealed record PlaybackSnapshot {
 internal bool AcceptsSeek(Guid entry,double seconds) =>
  entry!=Guid.Empty && entry==CurrentEntryId && double.IsFinite(seconds) && seconds>=0;
 public CoreTrack[] Tracks {get;init;}=[]; public CoreLyric[] Lyrics {get;init;}=[];
 public CoreQueueEntry[] QueueEntries {get;init;}=[];public Guid CurrentEntryId {get;init;}
 public int[] Queue {get;init;}=[];public int[] Favorites {get;init;}=[];public int[] History {get;init;}=[];public CoreList[] Lists {get;init;}=[];
 public string ImportStatus {get;init;}=""; public bool Importing {get;init;}
 public int Mode {get;init;}
 public int CurrentId {get;init;}public double Position {get;init;}public double Duration {get;init;}public float Volume {get;init;}
 public bool Playing {get;init;}public bool Paused {get;init;}public int LyricIndex {get;init;}=-1;public string Error {get;init;}="";public long Revision {get;init;}
}
public interface INightflightPlayback:IDisposable {
 PlaybackSnapshot State{get;}event Action<PlaybackSnapshot>? Changed;
 Task QueueEntryAsync(string op,Guid entryId,Guid target=default);Task PlaylistEntryAsync(string op,long listId,long entryId,int target=0);
 Task QueueAsync(string op,int id=0,int target=0);Task SetModeAsync(int mode);Task PlaylistAsync(string op,string name="",long listId=0,int songId=0,int target=0);
 Task ImportFilesAsync(string[] files,CancellationToken cancel);Task InitializeAsync();Task PlayAsync(int id);Task ToggleAsync(int selected);Task PreviousAsync();Task NextAsync();Task StopAsync();
 Task SeekAsync(double seconds);Task SeekLyricAsync(int index);Task VolumeAsync(double value);Task MuteAsync();Task FavoriteAsync(int id);Task ClearHistoryAsync();Task AddNextAsync(int id);
}
// The ONLY UI-to-production adapter. Arrays are display snapshots, never a second queue/database.
internal sealed partial class CorePlaybackAdapter:INightflightPlayback {
 readonly OfflineWindowRoot root;readonly IPlaybackCommands commands;readonly Dictionary<int,SongItem> items=new();
 internal BassSpectrumSource CreateDesktopSpectrumSource() => new(root.Coordinator.Player);
 internal void DisableLegacyDesktopSpectrum() => root.Player.SetNowPlayingVisualizerEnabled(false);
 internal double TrialDecodedRms=>root.Coordinator.Player.GetActiveAnalysisSnapshot().Rms;
 internal int SeekSubmissions,VolumeSubmissions;CoreTrack[] trackSnapshot=[];CoreLyric[] lyricSnapshot=[];CoreQueueEntry[] queueEntrySnapshot=[];int[] queueSnapshot=[];bool queueDirty=true,lyricsDirty=true;int posted,disposed;long revision;int[] favorites=[],history=[];CoreList[] lists=[];string error="";
 // Keep track fades separate from the persisted user volume.
 const int FadeSteps=10;
 const int FadeStepMs=25;
 bool fading;Guid lastFadeEntry;
 public PlaybackSnapshot State{get;private set;}=new();public event Action<PlaybackSnapshot>? Changed;
 internal CorePlaybackAdapter(OfflineWindowRoot root){this.root=root;commands=root.Player;root.Player.PersistControlledLocalSubset=P2AWorkspace.M223Normal;InitializeKugou();EnableDesktopUnavailableHandling();root.Player.PropertyChanged+=OnProperty;root.Player.PlaybackQueue.CollectionChanged+=OnQueueCollection;root.Player.LyricLines.CollectionChanged+=OnLyricCollection;LocalMusicRecordStore.FavoritesChanged+=OnFavorites;root.ViewModel.History.Songs.CollectionChanged+=OnHistory;}
 public async Task InitializeAsync(){await root.ViewModel.InitializeAsync();await ReloadAllAsync();Program.StartupMark("library_load_complete",measures:new{tracks=trackSnapshot.Length});RefreshRecords();if(PersistQueue){root.Player.ApplySavedPlaybackModePreference();if(!Program.Desktop||R2.DesktopPreferences.Behavior.RestoreQueue){await root.Player.RestoreCachedPlaybackQueueAsync();if(root.Player.ControlledQueueReadError!=null)error="队列恢复已拒绝："+root.Player.ControlledQueueReadError;}}Publish();}
 internal bool ChangeDesktopOutput(int id)
 {
  if(!root.Player.SetOutputDevice(id))return false;
  var previous=SettingsManager.Settings.AudioOutputDeviceId;
  SettingsManager.Settings.AudioOutputDeviceId=id;
  try { SettingsManager.Save();return true; }
  catch(IOException){SettingsManager.Settings.AudioOutputDeviceId=previous;root.Player.SetOutputDevice(previous);return false;}
 }
 private Dictionary<string,int>? idsByPath;
 private int nullPathId;

 private void RebuildPathIndex()
 {
  var index=new Dictionary<string,int>(items.Count,StringComparer.OrdinalIgnoreCase);
  nullPathId=0;
  foreach(var (id,song) in items)
  {
   if(song.LocalFilePath is { } path) index.TryAdd(path,id);
   else if(nullPathId==0) nullPathId=id;
  }
  idsByPath=index;
 }

 int Id(SongItem? song)
 {
  if(song==null) return 0;
  if(idsByPath==null) RebuildPathIndex();
  return song.LocalFilePath is { } path ? idsByPath!.GetValueOrDefault(path) : nullPathId;
 }

 // R40-B A: m3u export needs the local path behind a snapshot track id.
 internal SongItem? LocalItem(int id)=>items.GetValueOrDefault(id);
 SongItem Song(int id){if(!items.TryGetValue(id,out var s))throw new InvalidOperationException("仅允许当前隔离测试曲目");if(s.LocalSourceType=="ProviderStream"){if(!ProviderStreamRegistry.Allows(s.LocalFilePath))throw new UnauthorizedAccessException("平台许可失效");return s;}if(s.LocalSourceType!="LocalFile"||s.LocalTrackId<=0||!string.IsNullOrEmpty(s.RemoteUrl))throw new IOException("曲目来源不属于受控本地媒体");if(OfflineStartupProfile.Active)OfflineStartupProfile.Current.DemandMedia(s.LocalFilePath!);return s;}
 internal async Task ReloadAllAsync(){var all=await Task.Run(()=>Store.GetAllLocalTracksAsync());var ephemeral=items.Where(x=>x.Value.LocalSourceType=="ProviderStream").ToArray();items.Clear();foreach(var t in all)items[checked((int)t.Id)]=LocalMusicLibraryViewModel.ToSongItem(t);foreach(var row in ephemeral)items.Add(row.Key,row.Value);
  RebindLocalQueuePaths();
  RebuildTrackSnapshot();var loaded=new List<CoreList>();var custom=await ReadEditablePlaylistIdsAsync();foreach(var list in await root.Library.GetPlaylistsAsync()){var entries=await Store.GetPlaylistEntriesAsync(list.Id);loaded.Add(new(list.Name,entries.Select(t=>(int)t.Track.Id).ToArray(),list.Id,entries.Select(t=>t.EntryId).ToArray(),custom.Contains(list.Id)));}lists=loaded.ToArray();}
 public async Task ImportFilesAsync(string[] files,CancellationToken cancel){if(OfflineStartupProfile.Active&&!OfflineStartupProfile.Current.Import)throw new IOException("Import capability required");foreach(var chunk in files.Chunk(20)){cancel.ThrowIfCancellationRequested();await root.ViewModel.ImportSelectedAsync(chunk,cancel);}await ReloadAllAsync();RefreshRecords();Publish();}
 internal string ImportStatus=>root.ViewModel.Status;
 // Published arrays are immutable snapshots. Replace them only on a records change.
 void RefreshRecords(){favorites=LocalMusicRecordStore.LoadFavorites().Select(Id).Where(i=>i>0).ToArray();history=LocalMusicRecordStore.LoadHistory().Select(Id).Where(i=>i>0).ToArray();}
 void OnHistory(object? sender,NotifyCollectionChangedEventArgs e){history=root.ViewModel.History.Songs.Select(Id).Where(x=>x>0).ToArray();Schedule();}
 void OnProperty(object? sender,PropertyChangedEventArgs e)=>Schedule();void OnQueueCollection(object? s,NotifyCollectionChangedEventArgs e){queueDirty=true;Schedule();}void OnLyricCollection(object? s,NotifyCollectionChangedEventArgs e){lyricsDirty=true;Schedule();}void OnFavorites(){RefreshRecords();Schedule();}
 void Schedule(){if(disposed!=0||Interlocked.Exchange(ref posted,1)!=0)return;Dispatcher.UIThread.Post(()=>{Interlocked.Exchange(ref posted,0);if(disposed==0)Publish();});}
 void Publish()
 {
  var p=root.Player;
  if(lyricsDirty)
  {
   lyricsDirty=false;
   lyricSnapshot=p.RenderLyricLines.Select(CoreLyric.FromRender).ToArray();
  }
  var current=p.CurrentPlayingSong;
  SelectMember(current);
  SyncOrigin(p.IsPlayingAudio ? current : null);
  int currentId=Id(current);
  if(currentId>0&&p.IsPlayingAudio&&current is { } active&&active.QueueEntryId!=lastFadeEntry)
  {
   lastFadeEntry=active.QueueEntryId;
   AutoFadeIn();
  }
  if(queueDirty)
  {
   queueDirty=false;
   using var timing=new R2.ListEventMeter("queueSnapshotRebuild",p.PlaybackQueue.Count);
   var entries=new CoreQueueEntry[p.PlaybackQueue.Count];
   var mapped=new int[entries.Length];
   int index=0, count=0;
   foreach(var song in p.PlaybackQueue)
   {
    int id=ReferenceEquals(song,current)?currentId:Id(song);
    entries[index++]=new CoreQueueEntry(song.QueueEntryId,id);
    if(id>0) mapped[count++]=id;
   }
   if(count!=mapped.Length) Array.Resize(ref mapped,count);
   queueEntrySnapshot=entries;
   queueSnapshot=mapped;
  }
  State=new(){QueueEntries=queueEntrySnapshot,CurrentEntryId=current?.QueueEntryId??Guid.Empty,Tracks=trackSnapshot,Lyrics=lyricSnapshot,Queue=queueSnapshot,Mode=(int)root.Player.CurrentPlayMode,ImportStatus=root.ViewModel.Status,Importing=root.ViewModel.IsImporting,Favorites=favorites,History=history,Lists=lists,CurrentId=currentId,Position=p.CurrentPositionSeconds,Duration=p.TotalDurationSeconds,Volume=p.MusicVolume,Playing=p.IsPlayingAudio,Paused=root.Coordinator.Player.IsPaused,LyricIndex=p.CurrentLyricIndex,Error=error,Revision=++revision};Changed?.Invoke(State);}
 async Task Run(string name,Func<Task> action){if(disposed!=0)return;var watch=System.Diagnostics.Stopwatch.StartNew();try{error="";await action();if(name is "Play" or "Previous" or "Next" or "Favorite" or "ClearHistory")RefreshRecords();}catch(Exception e){error=e.GetType().Name+"："+e.Message;Program.Log("CORE_SAFE_ERROR",new{name,type=e.GetType().Name});}finally{Publish();watch.Stop();Program.Log("CORE_ACTION",new{name,ms=watch.Elapsed.TotalMilliseconds,State.CurrentId,State.Playing,State.Position,error=error.Length>0});}}
 static bool FadeEnabled=>R2.DesktopPreferences.Behavior.FadeBetweenTracks;
 async Task<bool> FadeOutAsync()
 {
  if(!FadeEnabled||fading)return false;
  var p=root.Player;
  var start=p.MusicVolume;
  if(!p.IsPlayingAudio||start<=0.002f)return false;
  fading=true;
  try
  {
   Program.Log("TRACK_FADE",new{phase="out",steps=FadeSteps,stepMs=FadeStepMs});
   for(var step=1;step<=FadeSteps;step++)
   {
    if(disposed!=0)break;
    root.Coordinator.Player.SetTrackFade(1f-step/(float)FadeSteps);
    await Task.Delay(FadeStepMs);
   }
  }
  catch(Exception e){Program.Log("FADE_OUT_ERROR",new{type=e.GetType().Name});}
  return true;
 }
 async Task FadeInAsync()
 {
  if(!fading)return;
  var player=root.Coordinator.Player;
  try
  {
   if(!root.Player.IsPlayingAudio)return;
   Program.Log("TRACK_FADE",new{phase="in",steps=FadeSteps,stepMs=FadeStepMs});
   for(var step=1;step<=FadeSteps;step++)
   {
    if(disposed!=0 || !root.Player.IsPlayingAudio)break;
    player.SetTrackFade(step/(float)FadeSteps);
    await Task.Delay(FadeStepMs);
   }
  }
  catch(Exception e){Program.Log("FADE_IN_ERROR",new{type=e.GetType().Name});}
  finally
  {
   fading=false;
   if(disposed==0)player.SetTrackFade(1f);
  }
 }
 // Automatic advance: core already started the next track, so only the incoming fade is possible here.
 void AutoFadeIn()
 {
  if(!FadeEnabled||fading||root.Coordinator.Player.IsCrossfading)return;
  if(!root.Player.IsPlayingAudio||root.Player.MusicVolume<=0.002f)return;
  fading=true;
  root.Coordinator.Player.SetTrackFade(0f);
  _=FadeInAsync();
 }
 private async Task WithTrackFadeAsync(Func<Task> play)
 {
  var faded=await FadeOutAsync();
  try { await play(); }
  finally { if(faded)await FadeInAsync(); }
 }
 public Task PlayAsync(int id)=>Run("Play",async()=>{
  PlaybackQueueManager.DemandCapacity(items.Values.ToArray());
  await WithTrackFadeAsync(()=>commands.PlayAsync(Song(id),items.Values.ToArray()));
  await root.ViewModel.History.LoadAsync();
  if(!root.Player.IsPlayingAudio)throw new InvalidOperationException("音频未开始，请检查受控音源或设备");
 });
 public Task ToggleAsync(int selected)=>State.CurrentId==0?(root.Player.PlaybackQueue.Count>0?QueueEntryAsync("play",root.Player.PlaybackQueue[0].QueueEntryId):PlayAsync(selected)):Run("Toggle",async()=>{if(root.Coordinator.Player.IsStopped){var current=root.Player.CurrentPlayingSong;
 var song=current??Song(State.CurrentId);
 await WaitForDesktopQueueEntryAsync(song);
 if(!ReferenceEquals(current,root.Player.CurrentPlayingSong)||!root.Coordinator.Player.IsStopped)return;
 await commands.PlayAsync(song);if(!root.Player.IsPlayingAudio)throw new InvalidOperationException("音频未开始，请检查受控音源或设备");await root.ViewModel.History.LoadAsync();RefreshRecords();}else await root.Player.ToggleDesktopTransportAsync();});
 public Task PreviousAsync()=>Run("Previous",()=>WithTrackFadeAsync(()=>commands.PlayPreviousAsync()));public Task NextAsync()=>Run("Next",()=>WithTrackFadeAsync(()=>commands.PlayNextAsync()));
 public Task StopAsync()=>Run("Stop",()=>{commands.Stop();return Task.CompletedTask;});
 public Task SeekAsync(double seconds)=>Run("Seek",()=>{
  if(Program.Desktop && (root.Player.CurrentPlayingSong is not { } active ||
     !State.AcceptsSeek(active.QueueEntryId,seconds)))return Task.CompletedTask;
  SeekSubmissions++;
  var player=root.Coordinator.Player;
  var target=Math.Clamp(seconds,0,Math.Max(0,root.Player.TotalDurationSeconds));
  root.Player.CurrentPositionSeconds=target;
  if(Program.Desktop && player.IsStopped && root.Player.CurrentPlayingSong is { } selected)
   desktopResume=(selected.QueueEntryId,target);
  else if(Math.Abs(player.GetPosition().TotalSeconds-target)>.025)
   player.SetPosition(TimeSpan.FromSeconds(target));
  root.Player.SyncLyricsAfterSeek(target);
  return Task.CompletedTask;
 });
 public Task SeekLyricAsync(int index)=>Run("SeekLyric",()=>{if(index<0||index>=root.Player.LyricLines.Count)throw new ArgumentOutOfRangeException(nameof(index));root.Player.SeekToLyricLineCommand.Execute(TimeSpan.FromMilliseconds(root.Player.LyricLines[index].StartTime));return Task.CompletedTask;});
 public Task VolumeAsync(double value)=>Run("Volume",async()=>{VolumeSubmissions++;var target=(float)Math.Clamp(value,0,1);if(target==0&&root.Player.MusicVolume>0){await RememberPreMuteAsync();root.Player.ToggleMute(true);}else root.Player.MusicVolume=target;});
 public Task MuteAsync()=>Run("Mute",async()=>{if(Program.Desktop&&root.Player.MusicVolume<=0){root.Player.MusicVolume=Math.Clamp(R2.DesktopPreferences.Behavior.PreMuteVolume,0.01f,1);return;}await RememberPreMuteAsync();root.Player.ToggleMute();if(root.Player.MusicVolume<=0&&State.Volume==0)root.Player.MusicVolume=.35f;});
 private Task RememberPreMuteAsync()
 {
  var volume=root.Player.MusicVolume;
  return Program.Desktop&&volume>0?R2.DesktopPreferences.SetBehaviorAsync(options=>options with {PreMuteVolume=volume}):Task.CompletedTask;
 }
 public Task FavoriteAsync(int id)=>Run("Favorite",()=>{var song=Song(id);if(song.LocalSourceType=="ProviderStream")throw new InvalidOperationException("平台收藏尚未接入，不写入本地收藏");bool expected=!LocalMusicRecordStore.IsFavorite(song);LocalMusicRecordStore.ToggleFavorite(song);if(LocalMusicRecordStore.IsFavorite(song)!=expected)throw new IOException("收藏未保存，保留原状态");root.ViewModel.Favorites.Refresh();return Task.CompletedTask;});
 public Task ClearHistoryAsync()=>Run("ClearHistory",()=>root.ViewModel.History.ClearHistoryCommand.ExecuteAsync(null));
 public Task AddNextAsync(int id)=>Run("AddNext",()=>{commands.AddToNext(NextCatalogSong(id));return Task.CompletedTask;});
 public void Dispose(){if(Interlocked.Exchange(ref disposed,1)!=0)return;StopWatchdog();try{if(PersistQueue)root.Player.FlushControlledQueue();}catch(Exception e){Program.Result=2;Program.Log("QUEUE_CLOSE_WRITE_ERROR",new{type=e.GetType().Name,oldCacheRetained=true});}root.Player.PropertyChanged-=OnProperty;root.Player.PlaybackQueue.CollectionChanged-=OnQueueCollection;root.Player.LyricLines.CollectionChanged-=OnLyricCollection;LocalMusicRecordStore.FavoritesChanged-=OnFavorites;root.ViewModel.History.Songs.CollectionChanged-=OnHistory;Kugou.Revoked-=ProviderRevoked;ProviderRevoked();Kugou.Dispose();ReleaseNeteaseForExit();ReleaseQqForExit();Providers.Dispose();commands.Stop();}
}
