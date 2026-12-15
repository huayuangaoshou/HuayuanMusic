using HuayuanPreview.R2;
using Avalonia.Threading;
using KugouAvaloniaPlayer.ViewModels;

namespace HuayuanPreview;

internal sealed partial class CorePlaybackAdapter
{
    private readonly Dictionary<string,string> unavailable = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> neteaseLoadFailures = new(StringComparer.Ordinal);
    // R12-1 有界保护：连续自动跳歌计数，DesktopPlaybackStarted(TrackRecovered) 时归零；≥5 停跳。
    private int autoSkipStreak;
    // R12-1 连接假死看门狗状态：记录上次观察到的 CurrentId/Position 与连续无进度次数。
    private DispatcherTimer? watchdog;
    private int watchdogCurrentId;
    private double watchdogLastPosition;
    private int watchdogStallCount;
    internal event Action<string>? DesktopUnavailableChanged;
    private string AvailabilityKey(SongItem song)
    {
        var id=Id(song);
        return providerTrackKeys.TryGetValue(id,out var key)?key:"local:"+id;
    }
    internal bool IsUnavailable(TrackRow row)=>missingLocal.Contains(row.CatalogIdentity) || unavailable.ContainsKey(row.CatalogIdentity);
    internal string? UnavailableReason(TrackRow row)=>missingLocal.Contains(row.CatalogIdentity)
        ? "本地文件缺失，放回原路径后请重新扫描" : unavailable.GetValueOrDefault(row.CatalogIdentity);
    internal void MarkQqMediaDenied(TrackRow row,string reason)
    {
        unavailable[row.CatalogIdentity]=reason;
        DesktopUnavailableChanged?.Invoke(reason);
    }

    // R12-2 失败原因分类（五桶）。core DesktopSourceUnavailable 事件仅传 deviceFailure bool，
    // 不携带 PlaybackSourceFailureReason 细分，故 VIP_ONLY / COPYRIGHT_REMOVED / AUTH_REQUIRED
    // 在事件型路径无法可靠区分——诚实降为 UNKNOWN 兜底，绝不编造分类。
    // 能可靠区分的仅：Device（deviceFailure=true）、NetworkTimeout（看门狗判定假死）。
    internal enum PlayFailureBucket { Unknown, Device, VipOnly, CopyrightRemoved, AuthRequired, NetworkTimeout }
    private static string BucketText(PlayFailureBucket bucket)=>bucket switch
    {
        PlayFailureBucket.Device => "无法播放，请检查音频输出设备",
        PlayFailureBucket.VipOnly => "VIP 专享歌曲，需要会员权限",
        PlayFailureBucket.CopyrightRemoved => "版权限制，暂无法播放",
        PlayFailureBucket.AuthRequired => "酷狗登录已失效，请重新登录",
        PlayFailureBucket.NetworkTimeout => "网络异常，稍后自动重试或手动重试",
        _ => "暂时无法播放该歌曲，请稍后重试"
    };
    private void TrackUnavailable(SongItem song,bool deviceFailure)
    {
        // R12-2：设备问题归 Device；其余因 core 事件不传细分原因，归 UNKNOWN 兜底。
        var bucket=deviceFailure?PlayFailureBucket.Device:PlayFailureBucket.Unknown;
        var key=AvailabilityKey(song);
        var qqSource=key.StartsWith(QqPrefix,StringComparison.Ordinal);
        var typed=(qqSource?qqLoadFailures:neteaseLoadFailures).TryRemove(key,out var detail);
        if(qqSource)Program.Log("QQ_PLAY_FAILED",new { stage="source-unavailable",deviceFailure,hasProviderReason=typed });
        var reason=!deviceFailure&&typed?detail!:BucketText(bucket);
        if(!deviceFailure && CanReuseRegistration(Id(song),key))unavailable[key]=reason;
        DesktopUnavailableChanged?.Invoke(reason);
        // R12-1 A：事件型自动跳歌。设备问题绝不跳（跳谁都失败）。
        if(!deviceFailure)
        {
            var observed=root.Player.CurrentPlayingSong;
            AutoSkipToNext(song,observed);
        }
    }
    private void TrackUnavailableWithReason(SongItem song,string reason)
    {
        unavailable[AvailabilityKey(song)]=reason;
        DesktopUnavailableChanged?.Invoke(reason);
        var observed=root.Player.CurrentPlayingSong;
        AutoSkipToNext(song,observed);
    }
    private void TrackRecovered(SongItem song)
    {
        ApplyDesktopResumePosition(song);
        var key = AvailabilityKey(song);
        var recovered = missingLocal.Remove(key);
        if(unavailable.Remove(key) || recovered)DesktopUnavailableChanged?.Invoke("");
        // R12-1：成功播放（恢复）时熔断归零。
        autoSkipStreak=0;
        ResetWatchdog();
    }
    // R12-1 A：定位失败歌的下一个可用位置，直接 PlaySongAsync，不走 PlayNext/GetNext(null) 路径。
    private void AutoSkipToNext(SongItem failedSong,SongItem? observed)
    {
        if(!Program.Desktop)return;
        var queue=root.Player.PlaybackQueue;
        if(queue.Count==0)return;
        // 有界保护：连续 5 次失败停止自动跳歌。
        if(autoSkipStreak>=5)
        {
            DesktopUnavailableChanged?.Invoke("连续 5 首无法播放，已停止自动切歌");
            return;
        }
        autoSkipStreak++;
        // Dispatcher.UIThread.Post 执行，避开 _playSongLock 重入（core OnPlaybackEnded 同款姿势）。
        Dispatcher.UIThread.Post(async()=>
        {
            try
            {
                // 允许 core 清空选择或仍处于失败歌；仅当用户已切到第三首歌时让位。
                var now=root.Player.CurrentPlayingSong;
                if(now!=null&&!Equals(now,failedSong)&&!Equals(now,observed))return;
                var idx=queue.IndexOf(failedSong);
                if(idx<0)return;
                // 从下一位置循环找第一个未标 unavailable 的歌。
                SongItem? next=null;
                for(int i=1;i<=queue.Count;i++)
                {
                    var candidate=queue[(idx+i)%queue.Count];
                    if(CanPlayAutomatically(candidate))
                    {
                        next=candidate;
                        break;
                    }
                }
                if(next==null)
                {
                    // 队列里全是不可用歌：停下并提示，不 hang 不死循环。
                    commands.Stop();
                    DesktopUnavailableChanged?.Invoke("队列中没有可播放的歌曲");
                    return;
                }
                await root.Player.PlaySongAsync(next, queue.ToList());
            }
            catch(Exception error)
            {
                Program.Log("R12_AUTOSKIP_FAILED",new{type=error.GetType().Name,message=error.Message});
            }
        });
    }
    private bool CanPlayAutomatically(SongItem song)
    {
        if (DesktopQueueEntryIsPending(song)) return false;
        var key = AvailabilityKey(song);
        if (song.LocalSourceType=="ProviderStream" && !CanReuseRegistration(Id(song),key)) return false;
        return !missingLocal.Contains(key) && !unavailable.ContainsKey(key);
    }

    private void EnableDesktopUnavailableHandling()
    {
        if(!Program.Desktop)return;
        root.Player.UseDesktopUnavailableHandling=true;
        root.Player.DesktopSourceUnavailable+=TrackUnavailable;
        root.Player.DesktopPlaybackStarted+=TrackRecovered;
        root.Player.DesktopCanPlayAutomatically=CanPlayAutomatically;
        StartWatchdog();
    }
    // R12-1 B：连接假死看门狗。每 5s 检查；Playing==true 且 CurrentId 不变且 Position 纹丝不动，
    // 连续 3 次（约 15s）判定假死 → 标不可用 + 走 A 的跳歌（计入同一熔断）。
    private void StartWatchdog()
    {
        if(watchdog!=null)return;
        watchdog=new DispatcherTimer{Interval=TimeSpan.FromSeconds(5)};
        var census = new R2.TimerCensus("playbackWatchdog", watchdog);
        watchdog.Tick+=(_,_)=>{using var timing=census.Measure();WatchdogTick();};
        watchdog.Start();
    }
    private void ResetWatchdog()
    {
        watchdogCurrentId=0;
        watchdogLastPosition=0;
        watchdogStallCount=0;
    }
    private void WatchdogTick()
    {
        try
        {
            var state=State;
            var p=root.Player;
            var current=p.CurrentPlayingSong;
            if(!state.Playing||current==null)
            {
                ResetWatchdog();
                return;
            }
            var id=Id(current);
            var position=state.Position;
            // State.Revision 变化不算进度，只认 Position 位移与 CurrentId。
            if(id!=watchdogCurrentId)
            {
                watchdogCurrentId=id;
                watchdogLastPosition=position;
                watchdogStallCount=0;
                return;
            }
            if(Math.Abs(position-watchdogLastPosition)<0.05)
            {
                watchdogStallCount++;
                if(watchdogStallCount>=3)
                {
                    watchdogStallCount=0;
                    // R12-2：假死归 NetworkTimeout 桶，文案与分类体系一致。
                    TrackUnavailableWithReason(current,BucketText(PlayFailureBucket.NetworkTimeout));
                }
            }
            else
            {
                watchdogLastPosition=position;
                watchdogStallCount=0;
            }
        }
        catch(Exception error)
        {
            Program.Log("R12_WATCHDOG_ERROR",new{type=error.GetType().Name});
        }
    }
    private void StopWatchdog()
    {
        watchdog?.Stop();
        watchdog=null;
    }
}
