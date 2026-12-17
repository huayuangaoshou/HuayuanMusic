using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KugouAvaloniaPlayer.Services;
using KugouAvaloniaPlayer.Services.Startup;
namespace KugouAvaloniaPlayer.ViewModels;
public partial class PlayerViewModel {
 private volatile bool _controlledAudition;
 internal bool PersistControlledLocalSubset {get;set;}
 internal void RemoveControlledProviderEntries(IReadOnlySet<string> handles)
 {
  bool Owned(SongItem? song) => song?.LocalFilePath is { } path &&
      ProviderStreamRegistry.IsProvider(path) && handles.Contains(path);
  if(Owned(CurrentPlayingSong))
  {
   StopControlledPlayback();
   SelectQueueSongWithoutAudio(null);
  }
  foreach(var song in _queueManager.OriginalQueue.Where(Owned).ToArray())
   _queueManager.Remove(song);
 }
 internal string? ControlledQueueReadError=>_queueCacheService.LastReadError;
 internal IReadOnlyList<SongItem> OriginalControlledQueue=>_queueManager.OriginalQueue;
 internal bool UseDesktopUnavailableHandling { get; set; }
 internal event Action<SongItem,bool>? DesktopSourceUnavailable;
 internal event Action<SongItem>? DesktopPlaybackStarted;
 private bool desktopAutomaticStep;
 internal Func<SongItem,bool>? DesktopCanPlayAutomatically { get; set; }
 internal void ClearDesktopPlaybackSelection()
 {
  StopAndReset();
  if(CurrentPlayingSong!=null)CurrentPlayingSong.IsPlaying=false;
  CurrentPlayingSong=null;
  DisplayedPlayingSong=null;
  TotalDurationSeconds=0;
 }
 internal async Task PlayDesktopNextAvailableAsync(SongItem? from=null)
 {
  if(desktopAutomaticStep)return;
  desktopAutomaticStep=true;
  try
  {
   var candidate=from??CurrentPlayingSong;
   var seen=new HashSet<Guid>();
   int attempts=0;
   while(_queueManager.GetNext(candidate) is { } next && seen.Add(next.QueueEntryId) && attempts<32)
   {
    candidate=next;
    if(DesktopCanPlayAutomatically?.Invoke(next)==false)continue;
    attempts++;
    await PlayControlledQueueEntryAsync(next);
    if(_player.IsPlaying&&Equals(CurrentPlayingSong,next))return;
   }
   ClearDesktopPlaybackSelection();
  }
  finally{desktopAutomaticStep=false;}
 }
 internal void EditDesktopQueueOrder(SongItem[] visible, SongItem[] original)
 {
  if(CurrentPlayingSong is { } current && !visible.Any(song=>ReferenceEquals(song,current)))
   throw new InvalidOperationException("当前播放条目已变化");
  _queueManager.EditOrder(visible,original);
  ResetTransitionPipeline(true);
 }
 internal void RestoreDesktopQueue(IReadOnlyList<SongItem> visible,IReadOnlyList<SongItem> original,Guid selection,Models.PlayMode mode)
 {
  _queueManager.RestoreExact(visible,original,mode);
  SelectQueueSongWithoutAudio(visible.FirstOrDefault(song=>song.QueueEntryId==selection)??visible.FirstOrDefault());
 }
 internal void PrioritizeControlledQueueEntry(SongItem song)
 {
  _queueManager.AddToNext(song,CurrentPlayingSong);
  ResetTransitionPipeline(true);
 }
 readonly object _controlledCacheGate=new();long _cacheGeneration;long _queuePlaybackEpoch;long _controlledTransportEpoch;
 internal void StopControlledPlayback(){System.Threading.Interlocked.Increment(ref _controlledTransportEpoch);System.Threading.Interlocked.Increment(ref _playRequestVersion);CancelAndDisposeLoadCancellation();StopAndReset();}
 internal void SelectQueueSongWithoutAudio(SongItem? song){CurrentPlayingSong=song;DisplayedPlayingSong=song;TotalDurationSeconds=song?.DurationSeconds??0;CurrentPositionSeconds=0;IsPlayingAudio=false;}
 internal void SetControlledQueue(IReadOnlyList<SongItem> songs){PlaybackQueueManager.DemandCapacity(songs.ToArray());foreach(var s in songs)if(!ProviderStreamRegistry.Allows(s.LocalFilePath))OfflineStartupProfile.Current.DemandMedia(s.LocalFilePath!);StopControlledPlayback();_queueManager.RestoreQueue(songs);if(songs.Count>0)SelectQueueSongWithoutAudio(songs[0]);FlushControlledQueue();}
 internal void MoveControlledQueue(int from,int to){_queueManager.Move(from,to);FlushControlledQueue();}
 internal async Task PlayControlledQueueEntryAsync(SongItem song, SimpleAudio.PlaybackCutoff? cutoff=null){if(!_queueManager.PlaybackQueue.Contains(song))throw new InvalidOperationException("曲目不在队列");_queueManager.RecordNavigation(CurrentPlayingSong,song);await PlaySongAsync(song, cutoff:cutoff);}
 internal void FlushControlledQueue(){System.Threading.Interlocked.Increment(ref _cacheGeneration);CancelAndDisposeQueueCacheSaveCancellation();lock(_controlledCacheGate){_queueCacheService.Save(_queueManager.PlaybackQueue.ToArray(),CurrentPlayingSong,_queueManager.OriginalQueue.ToArray(),CurrentPlayMode,PersistControlledLocalSubset);}if(_queueCacheService.LastWriteError!=null)throw new InvalidOperationException("队列缓存保存失败："+_queueCacheService.LastWriteError);}
}
