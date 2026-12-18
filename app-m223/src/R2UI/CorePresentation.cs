using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Windows.Input;
using KugouAvaloniaPlayer.Models;
using KugouAvaloniaPlayer.Services;
namespace HuayuanPreview.R2;
// All arrays below are read-only projections of PlaybackSnapshot, never mutable playback owners.
public sealed class TrackRow:ObservableObject {
 internal PlaylistCue? Origin {get;set;}
 internal long SourcePosition {get;set;}
 internal long MemberSlot => MemberId>0 ? MemberId : SourcePosition;
 public CoreTrack Track {get;}public WorkspaceState Owner {get;}public Guid QueueId {get;}public long MemberId {get;}public long ListId {get;}
 public string Identity=>QueueId!=Guid.Empty?"q:"+QueueId:MemberId>0?$"m:{ListId}:{MemberId}":Owner.Local?$"t:{Track.Id}":Track.Key;
 public bool IsKugouTrack=>Track.Key.StartsWith("kugou-concept:",StringComparison.Ordinal);
 public bool IsNeteaseTrack=>Track.Key.StartsWith(CorePlaybackAdapter.NeteasePrefix,StringComparison.Ordinal);
 public bool IsQqTrack=>Track.Key.StartsWith(CorePlaybackAdapter.QqPrefix,StringComparison.Ordinal);
 internal HuayuanMusic.Provider.Qq.QqTrack? QqSource { get; init; }
 public bool NeedsQqVip => QqSource?.PayPlay == true && !Owner.Host.Adapter.HasQqVip;
 public bool ShowsQqVipBadge => QqSource?.PayPlay == true;
 internal const string QqVipMessage = "该曲目需要 QQ 音乐 VIP 会员";
 public long NeteaseArtistId { get; init; }
 public long NeteaseAlbumId { get; init; }
 public bool HasNeteaseArtist => NeteaseArtistId > 0;
 public bool HasNeteaseAlbum => NeteaseAlbumId > 0;
 public bool HasArtistLink => HasNeteaseArtist || !string.IsNullOrEmpty(QqSource?.SingerMid);
 public bool HasAlbumLink => HasNeteaseAlbum || !string.IsNullOrEmpty(QqSource?.AlbumMid);
 public bool ShowsHeart => IsQqTrack || CanFavorite;
 public bool ShowsInlineHeart => !IsQqTrack && !CanDownload;
 public bool ShowsOnlineRowActions => IsQqTrack || CanDownload;
 public bool IsProviderTrack=>IsKugouTrack||IsNeteaseTrack||IsQqTrack;
 public bool CanFavorite=>!IsQqTrack&&!IsNeteaseTrack||Program.Desktop;
 internal string CatalogIdentity { get; }
 private bool isQueueMatch;
 public bool IsQueueMatch { get => isQueueMatch; internal set => SetProperty(ref isQueueMatch, value); }
 public string QueueSource => IsQqTrack ? "QQ音乐" : IsNeteaseTrack ? "网易云" : IsKugouTrack ? "酷狗" : "本地";
 internal bool MatchesQueueTerms(string[] terms)
 {
  foreach (var term in terms)
   if (!Name.Contains(term,StringComparison.OrdinalIgnoreCase) && !Singer.Contains(term,StringComparison.OrdinalIgnoreCase) &&
       !AlbumName.Contains(term,StringComparison.OrdinalIgnoreCase) && !QueueSource.Contains(term,StringComparison.OrdinalIgnoreCase) &&
       !SourceLabel.Contains(term,StringComparison.OrdinalIgnoreCase)) return false;
  return true;
 }
 public string SourceLabel=>IsProviderTrack?"在线":"本地";
 public bool CanUseOnlineActions => Program.Desktop && IsKugouTrack && Owner.Host.KugouEnabled &&
     Owner.Host.Concept.M223CanQueue(Track.Key);
 public bool CanDownload => CanUseOnlineActions || Program.Desktop && (NeteaseId > 0 ||
     IsQqTrack && QqSource is not null && !NeedsQqVip);
 public bool CanUseComments => CanUseOnlineActions || Program.Desktop && (IsNeteaseTrack || IsQqTrack);
 internal long NeteaseId => IsNeteaseTrack && long.TryParse(Track.Key.AsSpan(CorePlaybackAdapter.NeteasePrefix.Length),
     System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : 0;
 public bool IsLosslessFile => !IsProviderTrack && Track.Key.EndsWith(".flac", StringComparison.OrdinalIgnoreCase);
 public bool IsDownloaded => Program.Desktop && Owner.Host.IsDownloaded(this);
 public TrackRow Song=>this;public string Name=>Track.Title;public string Singer=>Track.Artist;public string AlbumName=>Track.Album;public string Duration=>Track.Duration<=0?"—":$"{(int)Track.Duration/60:00}:{(int)Track.Duration%60:00}";
 private int number;
 public int Number { get=>number; internal set=>SetProperty(ref number,value); }
 private bool isSelected;
 public bool IsSelected { get => isSelected; set => SetProperty(ref isSelected, value); }
 private bool isBatchMode;
 public bool IsBatchMode { get => isBatchMode; internal set { if (SetProperty(ref isBatchMode, value)) { OnPropertyChanged(nameof(IsNumberVisible)); } } }
 public bool IsNumberVisible => !isBatchMode;
 public bool IsLocalTrack => Owner.Local && !IsProviderTrack;
 public bool IsPlaylistMember => Owner.Local && MemberId > 0;
 public bool IsCurrent => QueueId != Guid.Empty
     ? Owner.Host.Player.State.CurrentEntryId == QueueId
     : Owner.Host.Player.DisplayedPlayingSong is { } playing &&
       CatalogIdentity==playing.CatalogIdentity && (Origin==null||Owner.Host.Adapter.MatchesPlayingMember(this));
 public bool IsPlaying => IsCurrent && Owner.Host.Player.State.Playing;
 internal bool HasStaleRegistration => QueueId!=Guid.Empty && (IsQqTrack||IsNeteaseTrack) &&
  !Owner.Host.Adapter.CanReuseRegistration(Track.Id,CatalogIdentity);
 internal const string StaleRegistrationMessage="登录状态已变化，请从平台重新选择这首歌";
 public string? UnavailableReason => HasStaleRegistration ? StaleRegistrationMessage : NeedsQqVip ? QqVipMessage : Owner.Host.Adapter.UnavailableReason(this);
 public bool IsUnavailable => HasStaleRegistration || NeedsQqVip || Owner.Host.Adapter.IsUnavailable(this);
 public bool IsFavorite => IsQqTrack ? Owner.Host.QqWorkspace.IsQqLiked(QqSource?.Mid) : IsNeteaseTrack ? Owner.Host.IsNeteaseFavorite(NeteaseId) : IsKugouTrack ? Owner.Host.Player.IsKugouFavorite(Track.Key) :
     Owner.Host.Player.IsLocalFavorite(Track.Id);
 public string FavoriteLabel =>
  IsQqTrack && Owner.Host.QqWorkspace.QqLikePending(QqSource?.Mid) ? "正在核对 QQ 音乐红心" :
  IsNeteaseTrack && Owner.Host.NeteaseWorkspace.NeteaseLikePending(NeteaseId) ? "正在核对网易云红心" :
  IsQqTrack ? (IsFavorite ? "已喜欢 · QQ 音乐" : "未喜欢 · QQ 音乐") : IsNeteaseTrack ? (IsFavorite ? "已喜欢 · 网易云" : "未喜欢 · 网易云") : IsFavorite ? "取消收藏" : "收藏歌曲";
 private ICommand? favoriteCommand;
 public ICommand FavoriteCommand => favoriteCommand ??= new RelayCommand(()=>Owner.Host.Player.Favorite([this]));
 private ICommand? nextCommand;
 public ICommand NextCommand => nextCommand ??= new RelayCommand(()=>Owner.Host.Player.Next([this]));
 private ICommand? removeCommand;
 public ICommand RemoveCommand => removeCommand ??= new RelayCommand(()=>Owner.Host.Player.Remove([this]));
 public string RemoveLabel=>"移除 "+Name;public string QueuePlayLabel=>"播放 "+Name;
 public string TrialPlayId=>!Owner.Local&&ListId==2&&MemberId==1&&P2AWorkspace.M218BTarget&&CanUsePlatform?"M222.Target.Play":"";
 public string TrialAddId=>!Owner.Local&&ListId==2&&MemberId==1&&P2AWorkspace.M218BTarget&&CanUsePlatform?"M222.Target.Add":"";
 public string PlayLabel=>P2AWorkspace.M211StrictMemberIntent&&!Owner.Local?
    "播放 "+Name+" · 歌单第"+Owner.Host.Concept.M211MemberNumber(Track.Key)+"条":"播放 "+Name;
 public string AddLabel=>P2AWorkspace.M211StrictMemberIntent&&!Owner.Local?
    "入队 "+Name+" · 歌单第"+Owner.Host.Concept.M211MemberNumber(Track.Key)+"条":"入队 "+Name;
 public bool CanUsePlatform=>IsQqTrack ? !NeedsQqVip : IsNeteaseTrack||Owner.Local||
   (P2AWorkspace.M223Normal?Owner.Host.Concept.M223CanQueue(Track.Key):
    P2AWorkspace.M213RowMode?Owner.Host.Concept.M213CanQueue(Track.Key):
    Owner.Host.Concept.M209CanQueue(Track.Key));
 public bool CanInspectOffline=>P2AWorkspace.M212SnapshotPreview&&!Owner.Local&&MemberId>0;
 public string InspectLabel=>"核验歌单第"+MemberId+"条";
 private ICommand? inspectCommand;
 public ICommand InspectCommand => inspectCommand ??= new RelayCommand(()=>Owner.Host.Concept.M212InspectMember(ListId,MemberId,Track.Key));
 private ICommand? playCommand;
 public ICommand PlayCommand => playCommand ??= new RelayCommand(()=>{if(IsBatchMode&&QueueId!=Guid.Empty)return;if(Owner.Local||P2AWorkspace.M223Normal)Owner.Host.Player.Play(this);
  else if(P2AWorkspace.M213RowMode)Owner.Host.Concept.M213Submit(Track.Key,true);
  else Owner.Host.Concept.M209Submit(Track.Key,true);});
 private ICommand? addCommand;
 public ICommand AddCommand => addCommand ??= new RelayCommand(()=>{if(Owner.Local||P2AWorkspace.M223Normal)Owner.Host.Player.Append([this]);
  else if(P2AWorkspace.M213RowMode)Owner.Host.Concept.M213Submit(Track.Key,false);
  else Owner.Host.Concept.M209Submit(Track.Key,false);});
 public bool CanRemoveLocally => IsLocalTrack || IsPlaylistMember;
 public string RemoveLocalLabel => IsPlaylistMember ? "从歌单移除" : "从列表移除";
 private ICommand? removeLocalCommand;
 public ICommand RemoveLocalCommand => removeLocalCommand ??= new RelayCommand(()=>_ = Owner.RequestRemoveTracksAsync([this]));
 public TrackRow(CoreTrack track,WorkspaceState owner,Guid queueId=default,long memberId=0,long listId=0){Track=track;Owner=owner;QueueId=queueId;MemberId=memberId;ListId=listId;
  var key=track.Key;
  if(IsQqTrack)QqSource=Owner.Host.Adapter.QqSourceFor(key);
  var accountEnd=IsKugouTrack?key.IndexOf(':',"kugou-concept:".Length):-1;
  CatalogIdentity=IsNeteaseTrack||IsQqTrack ? key : accountEnd>0 ? key[..accountEnd]+key[key.LastIndexOf(':')..] : "local:"+track.Id;
 }
 internal void RefreshPlayback(bool currentChanged)
 {
  if(currentChanged)OnPropertyChanged(nameof(IsCurrent));
  OnPropertyChanged(nameof(IsPlaying));
 }
 public void Refresh(){OnPropertyChanged(nameof(IsDownloaded));OnPropertyChanged(nameof(Number));OnPropertyChanged(nameof(IsCurrent));OnPropertyChanged(nameof(IsPlaying));OnPropertyChanged(nameof(IsUnavailable));OnPropertyChanged(nameof(UnavailableReason));OnPropertyChanged(nameof(IsNumberVisible));}
 public void RefreshFavorite(){OnPropertyChanged(nameof(CanFavorite));OnPropertyChanged(nameof(ShowsHeart));OnPropertyChanged(nameof(IsFavorite));OnPropertyChanged(nameof(FavoriteLabel));}
 public void RefreshAccess(){OnPropertyChanged(nameof(NeedsQqVip));OnPropertyChanged(nameof(IsUnavailable));OnPropertyChanged(nameof(UnavailableReason));OnPropertyChanged(nameof(CanUsePlatform));OnPropertyChanged(nameof(CanUseOnlineActions));OnPropertyChanged(nameof(CanUseComments));OnPropertyChanged(nameof(CanDownload));OnPropertyChanged(nameof(ShowsInlineHeart));OnPropertyChanged(nameof(ShowsOnlineRowActions));RefreshFavorite();}
}
public sealed class CorePresentation:ObservableObject,IDisposable {
 readonly INightflightPlayback core;readonly Dictionary<Guid,TrackRow> queueViews=[];ShellModel? host;PlaybackSnapshot state;
 private int[]? indexedFavorites;
 private readonly HashSet<int> favoriteIds = new();
 internal bool IsLocalFavorite(int id)
 {
  if (!ReferenceEquals(indexedFavorites,state.Favorites))
  {
   favoriteIds.Clear();
   favoriteIds.UnionWith(state.Favorites);
   indexedFavorites=state.Favorites;
  }
  return favoriteIds.Contains(id);
 }
 public PlaybackSnapshot State=>state;public Task Pending {get;private set;}=Task.CompletedTask;
 public TrackRow[] DisplayPlaybackQueue {get;private set;}=[];public int DisplayPlaybackQueueCount=>state.QueueEntries.Length;
 public string QueueBadgeText=>DisplayPlaybackQueueCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
 public string QueueCountTooltip=>$"播放队列 · {DisplayPlaybackQueueCount:N0} 首";
 CorePlaybackAdapter.QueueUndo? undo;
 public bool CanUndoRemoval=>undo!=null;
 public string UndoLabel=>$"撤销移除 {undo?.Removed.Count ?? 0} 首";
 public int DuplicateCount {get;private set;}
 public bool HasDuplicates=>DuplicateCount>0;
 public string DuplicateLabel=>$"去重 {DuplicateCount} 首";
 public ICommand DeduplicateCommand {get;}
 public ICommand UndoRemovalCommand {get;}

 Guid[] Duplicates()=>CorePlaybackAdapter.DuplicateEntries(
  DisplayPlaybackQueue.Select(r=>(r.QueueId,r.CatalogIdentity)),state.CurrentEntryId);

 void SetUndo(CorePlaybackAdapter.QueueUndo? value)
 {
  undo=value;
  OnPropertyChanged(nameof(CanUndoRemoval));
  OnPropertyChanged(nameof(UndoLabel));
 }

 void RemoveEntries(Guid[] ids,bool protectCurrent=false)
 {
  if(ids.Length==0||core is not CorePlaybackAdapter adapter)return;
  Submit("remove",async()=>{
   SetUndo(null);
   SetUndo(await adapter.RemoveDesktopEntriesAsync(ids,protectCurrent));
   if(undo!=null)Notify($"已从队列移除 {undo.Removed.Count} 首");
  });
 }

 void UndoRemoval()
 {
  if(undo is not { } edit||core is not CorePlaybackAdapter adapter)return;
  Submit("undo",async()=>{
   if(undo!=edit)return;
   SetUndo(null);
   await adapter.UndoDesktopRemovalAsync(edit);
   DemandResult();
   Notify($"已恢复 {edit.Removed.Count} 首歌曲");
  });
 }

 public bool HasQueueTracks=>DisplayPlaybackQueueCount>0;
 public TrackRow? DisplayedPlayingSong=>queueViews.GetValueOrDefault(state.CurrentEntryId);
 public string ActiveLyric=>state.LyricIndex>=0&&state.LyricIndex<state.Lyrics.Length
  &&(state.Playing||state.Paused)?state.Lyrics[state.LyricIndex].Text:"";
 private double progressPosition;
 private long lastProgressSample;
 internal double ProgressPosition => progressPosition;
 internal event Action? ProgressUpdated;
 internal event Action? LyricsClockUpdated;
 public double PlaybackFraction=>state.Duration>0&&double.IsFinite(state.Duration)&&double.IsFinite(progressPosition)
  ? Math.Clamp(progressPosition/state.Duration,0,1) : 0;
 public string ProgressText=>$"{PositionText} / {DurationText}";
 public string PositionText=>FormatSeconds(progressPosition);
 public string DurationText=>FormatSeconds(state.Duration);
 public string NowPlayingCredit=>DisplayedPlayingSong is { } row
  ? string.Join("  ·  ", new[]{row.Singer,row.AlbumName}.Where(text=>!string.IsNullOrWhiteSpace(text))) : "";
 public string TransportStatus=>state.Playing?"播放中":state.Paused?"已暂停":"已停止";
 static string FormatSeconds(double value){var seconds=(int)Math.Max(0,value);return $"{seconds/60:00}:{seconds%60:00}";}
 public bool IsPlayingAudio=>state.Playing;public string PlaybackFeedback=>uiError.Length>0?uiError:"播放队列 · "+state.QueueEntries.Length;
 long failureNotices;
 string uiError="";public string UiError=>uiError;public event Action? Updated;
 public bool HasCurrentSong => DisplayedPlayingSong != null;
 public string NowPlayingTitle => DisplayedPlayingSong?.Name ?? "未播放";
 public bool HasPlaybackError => uiError.Length > 0 || State.Error.Length > 0;
 public bool IsMuted => State.Volume <= 0;
 public string ModeLabel => (PlayMode)State.Mode switch
 {
  PlayMode.RepeatOne => "单曲循环", PlayMode.Shuffle => "随机播放", PlayMode.Sequential => "顺序播放", _ => "列表循环"
 };
 public Geometry ModeIcon => Geometry.Parse((PlayMode)State.Mode switch
 {
  // 列表循环: 首尾相接的循环箭头
  PlayMode.Normal => "M7 7h10v3l4-4-4-4v3H5v6h2V7zm10 10H7v-3l-4 4 4 4v-3h12v-6h-2v4z",
  // 单曲循环: 循环箭头带 1
  PlayMode.RepeatOne => "M7 7h10v3l4-4-4-4v3H5v6h2V7zm10 10H7v-3l-4 4 4 4v-3h12v-6h-2v4zm-4-2V9h-1l-2 1v1h1.5v4H13z",
  // 随机播放: 交叉箭头
  PlayMode.Shuffle => "M10.59 9.17L5.41 4 4 5.41l5.17 5.17 1.42-1.41zM14.5 4l2.04 2.04L4 18.59 5.41 20 17.96 7.46 20 9.5V4h-5.5zm.33 9.41l-1.41 1.41 3.13 3.13L14.5 20H20v-5.5l-2.04 2.04-3.13-3.13z",
  // 顺序播放: 右箭头 + 终止线
  _ => "M3 11h10.17l-3.58-3.59L11 6l6 6-6 6-1.41-1.41L13.17 13H3v-2zM19 6h2v12h-2V6z"
 });
 public bool IsBuffering { get; private set; }
 internal event Action<string>? Toast;
 internal void NotifyUnavailable(string? reason=null)
 {
  failureNotices++;
  Notify(reason??"暂时无法播放该歌曲，请稍后重试");
 }
 internal void Notify(string message)=>Toast?.Invoke(message);
 public ICommand FavoriteCurrentCommand { get; }
 public ICommand CycleModeCommand { get; }
 public ICommand MuteCommand { get; }
 public ICommand ClearQueueCommand {get;}public ICommand PlaySongCommand {get;}public ICommand RemoveFromQueueCommand {get;}public ICommand PlayPreviousCommand {get;}public ICommand PlayNextCommand {get;}public ICommand TogglePlayPauseCommand {get;}public ICommand StopCommand {get;}
 public CorePresentation(INightflightPlayback core){this.core=core;state=core.State;progressPosition=state.Position;
  FavoriteCurrentCommand=new RelayCommand(()=>{if(DisplayedPlayingSong is { } row)Favorite([row]);});
  CycleModeCommand=new RelayCommand(()=>Submit("mode",()=>{
   // Match the core cycle order: 列表循环 → 顺序播放 → 随机播放 → 单曲循环 → 列表循环
   var next=(PlayMode)State.Mode switch {
    PlayMode.Normal=>PlayMode.Sequential,
    PlayMode.Sequential=>PlayMode.Shuffle,
    PlayMode.Shuffle=>PlayMode.RepeatOne,
    _=>PlayMode.Normal
   };
   return core.SetModeAsync((int)next);
  }));
  MuteCommand=new RelayCommand(()=>Submit("mute",core.MuteAsync));
  DeduplicateCommand=new RelayCommand(()=>RemoveEntries(Duplicates(),true));
  UndoRemovalCommand=new RelayCommand(UndoRemoval);
  ClearQueueCommand=new RelayCommand(()=>{
   if(Program.Desktop)RemoveEntries(DisplayPlaybackQueue.Select(r=>r.QueueId).ToArray());
   else Submit("clear",()=>core.QueueAsync("clear"));
  });
  PlaySongCommand=new RelayCommand<TrackRow>(r=>{if(r!=null)Play(r);});RemoveFromQueueCommand=new RelayCommand<TrackRow>(r=>{if(r!=null)Remove([r]);});
  PlayPreviousCommand=new RelayCommand(()=>Step(false));PlayNextCommand=new RelayCommand(()=>Step(true));StopCommand=new RelayCommand(()=>Submit("stop",()=>P2AWorkspace.M213RowMode&&host!=null?host.Concept.M216StopAsync():core.StopAsync()));
  TogglePlayPauseCommand=new RelayCommand(()=>Submit("toggle",async()=>{if(state.CurrentEntryId==Guid.Empty)throw new InvalidOperationException("请先选择歌曲");DemandEntry(state.CurrentEntryId);await core.ToggleAsync(state.CurrentId);DemandResult();}));
  core.Changed+=Refresh;
 }
 private FavoriteSync? kugouFavorites;

 public void Attach(ShellModel shell)
 {
  host=shell;
  kugouFavorites=new FavoriteSync(shell.Concept.IsDesktopFavorite,
   key=>shell.KugouEnabled&&shell.Concept.CanToggleDesktopFavorite(key),
   shell.Concept.ToggleDesktopFavoriteAsync, RefreshKugouFavorite,
   (_,error)=>
   {
    Program.Log("R39_FAVORITE_SYNC_FAILED",new { type=error?.GetType().Name??"UnexpectedServerState" });
    Notify("同步失败，已还原");
   });
  Refresh(core.State);
 }

 internal bool IsKugouFavorite(string key) => kugouFavorites?.IsFavorite(key) ?? false;
 internal Task FinishFavoriteSyncAsync() => Task.WhenAll(
  kugouFavorites?.FinishAsync() ?? Task.CompletedTask,
  host?.FinishQqLikesAsync() ?? Task.CompletedTask,
  host?.FinishNeteaseLikesAsync() ?? Task.CompletedTask);

 private void RefreshKugouFavorite(string key)
 {
  host?.RefreshBuiltKugouFavorites(key);
  foreach (var row in DisplayPlaybackQueue)
   if (string.Equals(row.Track.Key,key,StringComparison.OrdinalIgnoreCase)) row.RefreshFavorite();
 }
 void Refresh(PlaybackSnapshot next){
  if(next.Revision<state.Revision)return;
  var previous=state;
  bool transportChanged=next.Playing!=previous.Playing||next.Paused!=previous.Paused||next.CurrentEntryId!=previous.CurrentEntryId;
  bool durationChanged=next.Duration!=previous.Duration;
  bool modeChanged=next.Mode!=previous.Mode;
  bool queueChanged=!ReferenceEquals(previous.Tracks,next.Tracks)||
   (!ReferenceEquals(previous.QueueEntries,next.QueueEntries)&&!previous.QueueEntries.SequenceEqual(next.QueueEntries));
  bool lyricsChanged=!ReferenceEquals(previous.Lyrics,next.Lyrics);
  bool uiChanged=transportChanged||durationChanged||modeChanged||queueChanged||lyricsChanged||
   !ReferenceEquals(previous.Lists,next.Lists)||next.Importing!=previous.Importing||next.ImportStatus!=previous.ImportStatus||
   next.Error!=previous.Error||next.Volume!=previous.Volume||(!ReferenceEquals(previous.Favorites,next.Favorites)&&!previous.Favorites.SequenceEqual(next.Favorites))||
   (!ReferenceEquals(previous.History,next.History)&&!previous.History.SequenceEqual(next.History));
  state=next;
  if((queueChanged||modeChanged)&&undo!=null&&!undo.Matches(next.QueueEntries.Select(e=>e.EntryId),(PlayMode)next.Mode))
   SetUndo(null);
  if(durationChanged)OnPropertyChanged(nameof(DurationText));
  if(transportChanged||lyricsChanged||next.LyricIndex!=previous.LyricIndex)OnPropertyChanged(nameof(ActiveLyric));
  if(host!=null&&(queueChanged||DisplayPlaybackQueue.Length!=next.QueueEntries.Length)){
   UpdateQueueRows(host.LocalWorkspace,next);
  }
  SampleProgress(transportChanged||durationChanged||(!next.Playing&&next.Position!=previous.Position));
  if(next.Position!=previous.Position||transportChanged) LyricsClockUpdated?.Invoke();
  if(!uiChanged)return;
  OnPropertyChanged(nameof(TransportStatus));
  OnPropertyChanged(nameof(State));if(transportChanged||queueChanged){RefreshTransportRows(previous.CurrentEntryId,next.CurrentEntryId);OnPropertyChanged(nameof(DisplayedPlayingSong));OnPropertyChanged(nameof(NowPlayingTitle));OnPropertyChanged(nameof(NowPlayingCredit));OnPropertyChanged(nameof(HasCurrentSong));}if(modeChanged){OnPropertyChanged(nameof(ModeLabel));OnPropertyChanged(nameof(ModeIcon));}if(queueChanged){OnPropertyChanged(nameof(DisplayPlaybackQueueCount));OnPropertyChanged(nameof(QueueBadgeText));OnPropertyChanged(nameof(QueueCountTooltip));OnPropertyChanged(nameof(HasQueueTracks));}OnPropertyChanged(nameof(IsPlayingAudio));OnPropertyChanged(nameof(PlaybackFeedback));OnPropertyChanged(nameof(HasPlaybackError));OnPropertyChanged(nameof(IsMuted));Updated?.Invoke();
 }
 private void UpdateQueueRows(WorkspaceState owner,PlaybackSnapshot next)
 {
  var old=DisplayPlaybackQueue;
  var entries=next.QueueEntries;
  int start=0,endOld=old.Length,endNew=entries.Length;
  static bool Matches(TrackRow row,CoreQueueEntry entry)=>row.QueueId==entry.EntryId&&row.Track.Id==entry.TrackId;
  while(start<endOld&&start<endNew&&Matches(old[start],entries[start])) start++;
  if(start==endOld&&start==endNew) return;
  using var timing=new ListEventMeter("queueRowsRebuild",entries.Length);
  while(endOld>start&&endNew>start&&Matches(old[endOld-1],entries[endNew-1]))
  {
   endOld--;
   endNew--;
  }
  var rows=new TrackRow[entries.Length];
  Array.Copy(old,rows,start);
  Array.Copy(old,endOld,rows,endNew,old.Length-endOld);
  Dictionary<int,CoreTrack>? tracks=null;
  for(int i=start;i<endNew;i++)
  {
   var entry=entries[i];
   if(!queueViews.TryGetValue(entry.EntryId,out var row)||!Matches(row,entry))
   {
    tracks??=next.Tracks.ToDictionary(track=>track.Id);
    row=new TrackRow(tracks[entry.TrackId],owner,entry.EntryId);
   }
   rows[i]=row;
  }
  for(int i=start;i<endOld;i++) queueViews.Remove(old[i].QueueId);
  for(int i=start;i<endNew;i++) queueViews[rows[i].QueueId]=rows[i];
  DisplayPlaybackQueue=rows;
  DuplicateCount=Program.Desktop?Duplicates().Length:0;
  OnPropertyChanged(nameof(HasDuplicates));
  OnPropertyChanged(nameof(DuplicateLabel));
  int renumberEnd=endOld==endNew?endNew:rows.Length;
  for(int i=start;i<renumberEnd;i++) rows[i].Number=i+1;
  OnPropertyChanged(nameof(DisplayPlaybackQueue));
 }
 private void RefreshTransportRows(Guid oldEntry,Guid newEntry)
 {
  var affected=new HashSet<TrackRow>();
  AddNeighbors(oldEntry);
  AddNeighbors(newEntry);
  foreach(var row in affected) row.Refresh();

  void AddNeighbors(Guid entry)
  {
   if(!queueViews.TryGetValue(entry,out var row)) return;
   int index=row.Number-1;
   for(int i=Math.Max(0,index-1);i<Math.Min(DisplayPlaybackQueue.Length,index+2);i++)
    affected.Add(DisplayPlaybackQueue[i]);
  }
 }
 private void SampleProgress(bool force)
 {
  var now=Stopwatch.GetTimestamp();
  if(!force&&(state.Position==progressPosition||Stopwatch.GetElapsedTime(lastProgressSample,now)<TimeSpan.FromMilliseconds(250)))return;
  var textChanged=PositionText!=FormatSeconds(state.Position);
  progressPosition=state.Position;
  OnPropertyChanged(nameof(PlaybackFraction));
  lastProgressSample=now;
  if(textChanged)OnPropertyChanged(nameof(PositionText));
  if(textChanged||force)OnPropertyChanged(nameof(ProgressText));
  ProgressUpdated?.Invoke();
 }
 void DemandResult(){if(core.State.Error.Length>0)throw new InvalidOperationException(core.State.Error);}
 void DemandTrack(TrackRow row){if(!row.Owner.Local||!state.Tracks.Any(t=>t.Id==row.Track.Id&&t.Key==row.Track.Key))throw new InvalidOperationException("P2A 平台曲目只读 · 播放仅限隔离本地曲目");}
 void DemandPlayable(TrackRow row)
 {
  if(row.IsNeteaseTrack||row.IsQqTrack)
  {
   host!.Adapter.ValidateDesktopTrack(row,host.Concept);
   return;
  }
  if(row.Owner.Local){DemandTrack(row);return;}
  if(!P2AWorkspace.M223Normal||host?.Concept.M223CanQueue(row.Track.Key)!=true)
   throw new UnauthorizedAccessException(Program.Desktop ? "请登录酷狗并刷新曲目" : "请确认当前合成会话的播放权限");
 }
 CoreQueueEntry DemandEntry(Guid id)=>state.QueueEntries.SingleOrDefault(e=>e.EntryId==id)??throw new InvalidOperationException("队列条目已变化，请重新选择");
 public void Import(string[] paths) => Submit("Import", () => core.ImportFilesAsync(paths, CancellationToken.None));
 public Task SetVolume(double volume)
 {
  Submit("volume", () => core.VolumeAsync(volume));
  return Pending;
 }
 public void PlayAll(TrackRow[] rows) => Submit("play-all", async () =>
 {
  var playable = rows.Where(row => row.CanUsePlatform).ToArray();
  if (playable.Length == 0) return;
  if (Program.Desktop && host != null)
  {
   await host.Adapter.PlayDesktopListAsync(playable, 0, host.Concept);
   return;
  }
  if (playable.Length + State.QueueEntries.Length > PlaybackQueueManager.MaxQueueSize)
   throw new InvalidOperationException("当前队列容纳不下整张歌单，可选中部分曲目入队");
  var first = await Admit(playable[0]);
  await core.QueueEntryAsync("play", first);
  DemandResult();
  foreach (var row in playable.Skip(1))
   await Admit(row);
 });
 public Task Seek(double seconds) => Seek(state.CurrentEntryId, seconds);
 internal Task Seek(Guid entry, double seconds)
 {
  if(!state.AcceptsSeek(entry,seconds))return Task.CompletedTask;
  Submit("Seek", async () =>
  {
   // A pending transport operation may have replaced the entry after release.
   if(!core.State.AcceptsSeek(entry,seconds))return;
   await core.SeekAsync(seconds);
   SampleProgress(force:true);
  });
  return Pending;
 }
 private long playGeneration;
 public void Submit(string name,Func<Task> action){if(M219RStartup.Active&&name!="stop")return;var isPlay=name is "play" or "play-all";
 var ticket=isPlay||name=="stop"?++playGeneration:playGeneration;
 var prior=Pending;Pending=Run();async Task Run(){await prior;
 if(isPlay && ticket!=playGeneration)return;
 uiError="";var noticesBefore=failureNotices;bool transport=name is "play" or "play-all" or "next" or "previous" or "toggle";if(transport){IsBuffering=true;OnPropertyChanged(nameof(IsBuffering));}try{await action();DemandResult();}catch(Exception ex){uiError=name is "play" or "play-all" or "next" or "previous" or "toggle"?"暂时无法播放该歌曲，请稍后重试":"操作暂未完成，请重试";if(noticesBefore==failureNotices)Notify(uiError);Program.Log("R2_UI_FAILURE",new{name,type=ex.GetType().Name});}finally{if(transport){IsBuffering=false;OnPropertyChanged(nameof(IsBuffering));}Refresh(core.State);OnPropertyChanged(nameof(PlaybackFeedback));OnPropertyChanged(nameof(HasPlaybackError));Program.Log("R2_UI_READBACK",new{name,ok=uiError.Length==0&&state.Error.Length==0,state.Revision,hasError=state.Error.Length>0||uiError.Length>0,state.Playing,state.Paused,state.Position,state.LyricIndex,state.CurrentEntryId,queue=state.QueueEntries});}}}
 async Task<Guid> Admit(TrackRow row)
 {
  DemandPlayable(row);
  var before=core.State.QueueEntries.Select(e=>e.EntryId).ToHashSet();
  var trackId=await AdmitTrackAsync(row);
  await core.QueueAsync("append",trackId);DemandResult();
  var added=core.State.QueueEntries.Where(e=>!before.Contains(e.EntryId)).ToArray();
  if(added.Length!=1||added[0].TrackId!=trackId)throw new InvalidOperationException("队列追加回读不符");
  host?.Adapter.SetOrigin(added[0].EntryId,row);
  return added[0].EntryId;
 }
 private Task<int> AdmitTrackAsync(TrackRow row)
 {
  if(host!=null)return host.Adapter.AdmitDesktopTrackAsync(row,host.Concept);
  if(row.IsLocalTrack)return Task.FromResult(row.Track.Id);
  throw new InvalidOperationException("平台工作空间尚未就绪");
 }
 public void Play(TrackRow row)
 {
  if(row.HasStaleRegistration){Notify(TrackRow.StaleRegistrationMessage);return;}
  if (row.NeedsQqVip)
  {
   Program.Log("QQ_PLAY_FAILED", new { stage = "row", reason = "vip" });
   Notify(TrackRow.QqVipMessage);
   return;
  }
  Submit("play",async()=>
  {
  DemandPlayable(row);
  var id=row.QueueId;
  if(id==Guid.Empty && (row.IsQqTrack||row.IsNeteaseTrack))
  {
   await host!.Adapter.PlayCatalogTrackAsync(row,host.Concept);
   return;
  }
  if(id==Guid.Empty)id=await Admit(row);
  else if(DemandEntry(id).TrackId!=row.Track.Id)throw new InvalidOperationException("条目身份不匹配");
  await core.QueueEntryAsync("play",id);
  DemandResult();
  if(!core.State.Playing||core.State.CurrentEntryId!=id)throw new InvalidOperationException("音频未开始");
  });
 }
 internal enum RowPlayback { QueueEntry, SearchResult, List }
 internal static RowPlayback PlaybackFor(TrackRow row,bool search) =>
  row.QueueId!=Guid.Empty ? RowPlayback.QueueEntry : search ? RowPlayback.SearchResult : RowPlayback.List;

 internal void PlayFromList(TrackRow row, TrackRow[] visible, bool search)
 {
  var intent=PlaybackFor(row,search);
  if(!Program.Desktop||host==null||intent==RowPlayback.QueueEntry){Play(row);return;}
  if(!row.CanUsePlatform){Notify(row.NeedsQqVip?TrackRow.QqVipMessage:"当前曲目暂不可用");return;}
  if(intent==RowPlayback.SearchResult)
  {
   Submit("play",async()=>
   {
    var id=await InsertNextAsync(row);
    await core.QueueEntryAsync("play",id);
    DemandResult();
   });
   return;
  }
  var rows=visible.Where(item=>item.CanUsePlatform).ToArray();
  var start=Array.IndexOf(rows,row);
  Submit("play-all",()=>host.Adapter.PlayDesktopListAsync(rows,start,host.Concept));
 }
 private async Task<Guid> InsertNextAsync(TrackRow row)
 {
  DemandPlayable(row);
  var current=state.CurrentEntryId;
  bool Matches(TrackRow existing)=>existing.CatalogIdentity==row.CatalogIdentity &&
   (host==null || host.Adapter.CanReuseRegistration(existing.Track.Id,existing.CatalogIdentity));
  var id=row.QueueId;
  if(id==Guid.Empty)
  {
   var match=DisplayPlaybackQueue.FirstOrDefault(entry=>entry.QueueId!=current&&Matches(entry))
    ?? DisplayPlaybackQueue.FirstOrDefault(entry=>entry.QueueId==current&&Matches(entry));
   if(match==null&&host!=null)
   {
    var trackId=await AdmitTrackAsync(row);
    id=await host.Adapter.InsertNewDesktopNextAsync(trackId,current);
    DemandResult();
    host.Adapter.SetOrigin(id,row);
    return id;
   }
   id=match?.QueueId??await Admit(row);
  }
  var entries=core.State.QueueEntries;
  if(id==current)return id;
  if(current!=Guid.Empty&&entries.Any(entry=>entry.EntryId==current))await core.QueueEntryAsync("next",id);
  else if(entries.Length>0&&entries[0].EntryId!=id)await core.QueueEntryAsync("before",id,entries[0].EntryId);
  DemandResult();
  host?.Adapter.SetOrigin(id,row);
  return id;
 }
 public void Append(TrackRow[] rows)
 {
  if(Program.Desktop&&host!=null)
  {
   if(rows.Length==0)return;
   Submit("append-batch",async()=>{
    await host.Adapter.AppendDesktopRowsAsync(rows,host.Concept);
    DemandResult();
    Toast?.Invoke($"已追加 {rows.Length} 首到队尾");
   });
   return;
  }
  Submit("append-batch",async()=>{foreach(var r in rows){DemandPlayable(r);if(r.QueueId!=Guid.Empty)DemandEntry(r.QueueId);}foreach(var row in rows)await Admit(row);});
 }
 internal void MoveQueueSelection(TrackRow[] rows,int delta)
 {
  if(rows.Length==0||core is not CorePlaybackAdapter adapter)return;
  var placement=delta<0?CorePlaybackAdapter.QueuePlacement.Up:CorePlaybackAdapter.QueuePlacement.Down;
  Submit("move",()=>adapter.ArrangeQueueAsync(rows.Select(r=>r.QueueId).ToArray(),placement));
 }

 public void Next(TrackRow[] rows)=>Submit("next-batch",async()=>
 {
  if(Program.Desktop&&rows.Length>0&&rows.All(r=>r.QueueId!=Guid.Empty)&&core is CorePlaybackAdapter adapter)
  {
   var pending=rows.Where(r=>r.QueueId!=state.CurrentEntryId).ToArray();
   if(pending.Length==0){Toast?.Invoke("所选歌曲正在播放");return;}
   foreach(var row in pending)adapter.ValidateDesktopTrack(row,host!.Concept);
   await adapter.ArrangeQueueAsync(pending.Select(r=>r.QueueId).ToArray(),CorePlaybackAdapter.QueuePlacement.Next);
   DemandResult();
   Toast?.Invoke($"已安排 {pending.Length} 首接续播放");
   return;
  }
  foreach(var r in rows){DemandPlayable(r);if(r.QueueId!=Guid.Empty)DemandEntry(r.QueueId);}
  var inserted=new List<Guid>();
  foreach(var row in rows.Reverse())
  {
   if(Program.Desktop){inserted.Add(await InsertNextAsync(row));continue;}
   var id=row.QueueId==Guid.Empty?await Admit(row):row.QueueId;
   await core.QueueEntryAsync("next",id);DemandResult();
  }
  if(inserted.Count>0 && core is CorePlaybackAdapter desktop)
  {
   await desktop.ArrangeQueueAsync(inserted.Distinct().ToArray(),CorePlaybackAdapter.QueuePlacement.Next);
   DemandResult();
  }
  if(Program.Desktop&&rows.Length>0)Toast?.Invoke(rows.Length==1?"已安排下一首 · "+rows[0].Name:$"已安排 {rows.Length} 首接续播放");
 });
 public void Remove(TrackRow[] rows)
 {
  if(Program.Desktop&&rows.All(r=>r.QueueId!=Guid.Empty))
  {
   RemoveEntries(rows.Select(r=>r.QueueId).ToArray());
   return;
  }
  Submit("remove",async()=>{foreach(var row in rows){if(row.QueueId!=Guid.Empty){DemandEntry(row.QueueId);await core.QueueEntryAsync("remove",row.QueueId);}else{DemandTrack(row);if(row.MemberId<=0)throw new InvalidOperationException("不是本地歌单成员");await core.PlaylistEntryAsync("remove",row.ListId,row.MemberId);}DemandResult();}});
 }
 public void Move(TrackRow row,TrackRow target)=>Submit("move",async()=>{if(row.QueueId!=Guid.Empty){DemandEntry(row.QueueId);DemandEntry(target.QueueId);await core.QueueEntryAsync("before",row.QueueId,target.QueueId);}else{DemandTrack(row);var list=state.Lists.Single(l=>l.Id==row.ListId);var index=Array.IndexOf(list.EntryIds??[],target.MemberId);if(row.MemberId<=0||index<0||row.ListId!=target.ListId)throw new InvalidOperationException("歌单条目已变化");await core.PlaylistEntryAsync("move",row.ListId,row.MemberId,index);}DemandResult();});
 public void AddMembership(long listId,TrackRow[] rows)=>Submit("local-add",async()=>{foreach(var row in rows)DemandTrack(row);foreach(var row in rows){await core.PlaylistAsync("add",listId:listId,songId:row.Track.Id);DemandResult();}});
 public void Favorite(TrackRow[] rows)
 {
  if (M219RStartup.Active) return;
  if (host is not null && rows.Any(row=>row.IsNeteaseTrack))
   host.NeteaseWorkspace.ToggleNeteaseLikes(rows.Where(row=>row.IsNeteaseTrack).Select(row=>row.NeteaseId));

  if (host is not null && rows.Any(row=>row.IsQqTrack))
   host.QqWorkspace.ToggleQqLikes(rows.Where(row=>row.IsQqTrack).ToArray());

  bool unavailable=false;
  foreach (var row in rows.Where(row=>row.IsKugouTrack).DistinctBy(row=>row.Track.Key,StringComparer.OrdinalIgnoreCase))
  {
   if (host?.KugouEnabled!=true||!host.Concept.CanToggleDesktopFavorite(row.Track.Key))
   {
    unavailable=true;
    continue;
   }
   kugouFavorites?.Toggle(row.Track.Key);
   row.RefreshFavorite();
  }
  if (unavailable) Notify("请先登录酷狗，再收藏歌曲");

  var local=rows.Where(row=>!row.IsProviderTrack).ToArray();
  if (local.Length==0) return;
  Submit("favorite",async()=>
  {
   foreach (var row in local)
   {
    DemandTrack(row);
    await core.FavoriteAsync(row.Track.Id);
    DemandResult();
    row.RefreshFavorite();
   }
   host?.LocalWorkspace.RefreshFavoriteRows();
   DisplayedPlayingSong?.RefreshFavorite();
  });
 }
 void Step(bool next)=>Submit(next?"next":"previous",async()=>{if(state.CurrentId!=0)DemandEntry(state.CurrentEntryId);if(next)await core.NextAsync();else await core.PreviousAsync();DemandResult();});
 public void Dispose(){core.Changed-=Refresh;Updated=null;}
}
public partial class SongTableHeader:UserControl {public SongTableHeader(){InitializeComponent();}}
public partial class PlaylistCard:UserControl {public PlaylistCard(){InitializeComponent();}}
public sealed record PlaylistCardModel(string Title,string Description,Control Cover,ICommand OpenCommand,string AutomationId="",ICommand? PlayCommand=null)
{
 public bool CanPlay => PlayCommand != null;
}
public static class PreviewAssets {static Bitmap? placeholder;public static Bitmap Get()=>placeholder??=new Bitmap(AssetLoader.Open(new Uri("avares://HuayuanMusic.P17.Nightflight/Assets/r2-placeholder.png")));public static void Dispose(){placeholder?.Dispose();placeholder=null;}}
public partial class QueuePreview:UserControl {public QueuePreview(){InitializeComponent();AttachedToVisualTree+=(_,_)=>{if(DataContext is ShellModel shell)InteractionController.Attach(this.FindControl<ListBox>("QueueItems")!,shell.Workspace,shell.Player,true);};}}
