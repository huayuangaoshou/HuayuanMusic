using Avalonia;
using Avalonia.Collections;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Windows.Input;
namespace HuayuanPreview.R2;
// Adapted from I1-P1 and QueueMotion: only browser selection/sort/drag state lives here.
public sealed class InteractionController:ObservableObject {
 internal Action<TrackRow,Control,bool> ShowRowMenu {get;}
 // A controller references its list and workspace. Neither should be rooted by this registry.
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ListBox,InteractionController> attached=new();
 readonly ListBox list;readonly WorkspaceState owner;readonly CorePresentation player;readonly bool queue;
 TrackRow[] original=[];int sort;string field="";bool publishing;TrackRow? dragging,target;Point origin;bool moved;string[] snapshot=[];IPointer? pointer;DateTime ignoreDouble;
 private AvaloniaList<TrackRow>? queueItems;
 internal bool UseIncrementalItems { get; set; }
 readonly Border line=new(){Height=2,Background=Brushes.DodgerBlue,IsHitTestVisible=false,IsVisible=false,VerticalAlignment=VerticalAlignment.Top};
 public bool Editable=>!queue&&owner.Local&&owner.DetailPage!=null&&owner.Lists[owner.DetailPage]==list;public bool Dragging=>moved;public bool InsertionVisible=>line.IsVisible;public MenuFlyout? LastMenu {get;private set;}
 public string StatusText {get;private set;}="默认顺序 · 单击选择，双击播放";
 public ICommand SortTitleCommand {get;}public ICommand SortArtistCommand {get;}public ICommand SortAlbumCommand {get;}
 private bool hasCurrentTrack;
 // Per-list browsing is sticky until this view reopens or explicit playback succeeds.
 private bool manualBrowse;
 private long browseRevision;
 private readonly DispatcherTimer followTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
 private int scrollRequest;
 private Vector? pendingOffset;
 private Action? scrollStep;
 internal sealed record ViewState(Vector Offset, HashSet<string> Selected);
 public CorePresentation? ListPlayback => HasCurrentTrack ? player : null;
 private int currentListIndex=-1;
 public string CurrentListPosition => currentListIndex<0 ? "" : $"第 {currentListIndex+1} 行";
 public bool HasCurrentTrack {get=>hasCurrentTrack;private set=>SetProperty(ref hasCurrentTrack,value);}
 private bool batchMode;
 public bool BatchMode {get=>batchMode;private set=>SetProperty(ref batchMode,value);}
 internal bool BatchDeletable {get;set;}
 public bool BatchAvailable => queue ? Program.Desktop : owner.Local && BatchDeletable;
 public bool HasSelection => SelectedCount>0;
 public ICommand MoveUpCommand {get;}
 public ICommand MoveDownCommand {get;}
 public ICommand QueueNextCommand {get;}
 private int selectedCount;
 public int SelectedCount {get=>selectedCount;private set=>SetProperty(ref selectedCount,value);}
 public string SelectedCountLabel => $"已选 {selectedCount} 首";
 public ICommand ToggleBatchModeCommand {get;}
 public ICommand SelectAllCommand {get;}
 public ICommand DeleteSelectedCommand {get;}
 public ICommand ExitBatchCommand {get;}
 public bool AllSelected => selectedCount > 0 && selectedCount == (list.ItemsSource is ICollection<TrackRow> rows ? rows.Count : Items().Length);
 public string SelectAllLabel => AllSelected ? "取消全选" : "全选";
 public static InteractionController Attach(ListBox list,WorkspaceState owner,CorePresentation player,bool queue){if(attached.TryGetValue(list,out var old))return old;var c=new InteractionController(list,owner,player,queue);attached.Add(list,c);return c;}
 public static InteractionController For(ListBox list)=>Find(list)??throw new KeyNotFoundException();
 internal static InteractionController? Find(ListBox list)=>attached.TryGetValue(list,out var controller)?controller:null;
 internal bool IsOnlineSearch {get;set;}
 internal void PlayRow(TrackRow row)
 {
  if(BatchMode)return;
  var previous=player.Pending;
  var revision=++browseRevision;
  player.PlayFromList(row,Items(),IsOnlineSearch);
  if(!ReferenceEquals(previous,player.Pending))
   _=FollowPlayedRowAsync(row,revision,player.Pending);
 }
 private async Task FollowPlayedRowAsync(TrackRow row,long revision,Task playback)
 {
  await playback;
  // A later scroll, page switch or play request must win over a slow load.
  if(revision!=browseRevision||!player.State.Playing||player.HasPlaybackError||!row.IsCurrent)return;
  manualBrowse=false;
  FollowCurrent();
 }
 InteractionController(ListBox l,WorkspaceState o,CorePresentation p,bool q){list=l;owner=o;player=p;queue=q;SetStatus();l.SelectionMode=SelectionMode.Multiple;l.AutoScrollToSelectedItem=false;original=Items();
  SortTitleCommand=new RelayCommand(()=>Sort("title"));SortArtistCommand=new RelayCommand(()=>Sort("artist"));SortAlbumCommand=new RelayCommand(()=>Sort("album"));
  ToggleBatchModeCommand=new RelayCommand(()=>SetBatchMode(!BatchMode));
  SelectAllCommand=new RelayCommand(()=>{ if(AllSelected) list.SelectedItems?.Clear(); else list.SelectAll(); });
  DeleteSelectedCommand=new RelayCommand(()=>_=DeleteSelectedAsync());
  MoveUpCommand=new RelayCommand(()=>MoveSelected(-1));
  MoveDownCommand=new RelayCommand(()=>MoveSelected(1));
  QueueNextCommand=new RelayCommand(()=>player.Next(Selected()));
  ExitBatchCommand=new RelayCommand(()=>SetBatchMode(false));
  if(!queue)l.Items.CollectionChanged+=(_,_)=>{ firstBySong=null; nextOccurrence=null; };
  l.PropertyChanged+=(_,e)=>{if(e.Property==ItemsControl.ItemsSourceProperty&&!publishing){original=Items();SyncBatchRows();}};
  l.SelectionChanged+=(_,change)=>
  {
   if(!ReferenceEquals(change.Source,l))return;
   foreach(var item in change.RemovedItems)if(item is TrackRow removed)removed.IsSelected=false;
   foreach(var item in change.AddedItems)if(item is TrackRow added)added.IsSelected=true;
   SyncSelectionCount();
  };
  followTimer.Tick+=(_,_)=>scrollStep?.Invoke();
  l.AddHandler(InputElement.PointerWheelChangedEvent,(_,_)=>MarkManualScroll(),Avalonia.Interactivity.RoutingStrategies.Tunnel,true);
  l.AddHandler(InputElement.PointerPressedEvent,(_,e)=>{if(OnScrollBar(e.Source))MarkManualScroll();},Avalonia.Interactivity.RoutingStrategies.Tunnel,true);
  l.AddHandler(InputElement.PointerMovedEvent,(_,e)=>{if(e.GetCurrentPoint(l).Properties.IsLeftButtonPressed&&(e.Pointer.Type==PointerType.Touch||OnScrollBar(e.Source)))MarkManualScroll();},Avalonia.Interactivity.RoutingStrategies.Tunnel,true);
  l.AddHandler(InputElement.KeyDownEvent,(_,e)=>{if(e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)MarkManualScroll();},Avalonia.Interactivity.RoutingStrategies.Tunnel,true);
  l.DetachedFromVisualTree+=(_,_)=>SuspendFollow();
  l.DoubleTapped+=(_,e)=>{if(BatchMode||DateTime.UtcNow<ignoreDouble||FromButton(e.Source))return;var row=Hit(e.Source);if(row!=null&&(queue||row.CanUsePlatform||row.NeedsQqVip))PlayRow(row);e.Handled=true;};
  l.KeyDown+=(_,e)=>{
   if(e.Key==Key.C&&e.KeyModifiers==KeyModifiers.Control&&Selected() is {Length:>0} rows){
    _=R2ShellView.CopyTextAsync(list,string.Join(Environment.NewLine,rows.Select(r=>r.Name+" - "+r.Singer)));
    e.Handled=true;return;
   }
   if(e.Key==Key.Escape){if(BatchMode){SetBatchMode(false);e.Handled=true;return;}Cancel();e.Handled=true;}else if(e.Key==Key.A&&e.KeyModifiers.HasFlag(KeyModifiers.Control)){l.SelectAll();e.Handled=true;}else if(e.Key==Key.Enter&&BatchMode&&queue){e.Handled=true;}else if(e.Key==Key.Enter&&!FromButton(e.Source)){if(l.SelectedItem is TrackRow row&&(queue||row.CanUsePlatform||row.NeedsQqVip))PlayRow(row);e.Handled=true;}else if(e.Key==Key.Delete&&(queue||Editable||BatchMode)){if(BatchMode)_=DeleteSelectedAsync();else player.Remove(Selected());e.Handled=true;}else if(e.KeyModifiers.HasFlag(KeyModifiers.Control)&&e.Key is Key.Up or Key.Down&&(queue||Editable)){MoveSelected(e.Key==Key.Up?-1:1);e.Handled=true;}};
  ShowRowMenu=(row,anchor,atPointer)=>{
   if(!Items().Contains(row)||BatchMode&&!Selected().Contains(row))return;
   if(!Selected().Contains(row))l.SelectedItem=row;var selected=Selected();var menu=new AnchoredMenuFlyout();LastMenu=menu;
   void Add(string label,Action action,bool enabled=true)=>menu.Items.Add(new MenuItem{Header=label,Command=new RelayCommand(action),IsEnabled=enabled});
   bool local=selected.Length>0&&selected.All(r=>r.Owner.Local&&!r.IsProviderTrack);
   if(selected.Any(r=>r.NeedsQqVip))
   {
    if(selected.Length==1) Add("立即播放",()=>PlayRow(row),false);
    Add("下一首播放",()=>player.Next(selected),false);
    Add("追加到播放队列",()=>player.Append(selected),false);
   }
   if(selected.Length>0&&selected.All(r=>r.CanUsePlatform)){
    if(selected.Length==1&&!BatchMode)Add("立即播放",()=>PlayRow(selected[0]));
    Add("下一首播放",()=>player.Next(selected));
    Add("追加到播放队列",()=>player.Append(selected));
    menu.Items.Add(new Separator());
    if(selected.All(track=>track.CanFavorite))
     Add(selected.Length==1&&row.IsNeteaseTrack?row.FavoriteLabel:selected.Length==1&&row.IsFavorite?"取消红心":"收藏 / 红心",()=>player.Favorite(selected));
   }
   if(selected.Length==1){
   if (row.IsNeteaseTrack||row.IsQqTrack)
   {
    if (row.HasArtistLink) Add("查看歌手",()=>_ = owner.Host.ShowTrackCollectionAsync(row,true));
    if (row.HasAlbumLink) Add("查看专辑",()=>_ = owner.Host.ShowTrackCollectionAsync(row,false));
   }
   if (row.IsKugouTrack && owner.Host.KugouEnabled)
   {
    Add("查看歌手",()=>_ = owner.Host.ShowTrackCollectionAsync(row,true),!string.IsNullOrWhiteSpace(row.Singer));
    Add("查看专辑",()=>_ = owner.Host.ShowTrackCollectionAsync(row,false),!string.IsNullOrWhiteSpace(row.AlbumName));
   }
   if (list.FindAncestorOfType<R2ShellView>() is { } shell)
   {
    if(row.CanUseComments)Add("查看评论",()=>shell.OpenSongComments(row));
    if(row.CanDownload&&selected.Length==1)Add(row.IsDownloaded?"已下载":"下载歌曲",()=>_=shell.DownloadSongAsync(row),!row.IsDownloaded);
   }
   var copy=new MenuItem{Header="复制"};
   void Copy(string label,string text) => copy.Items.Add(new MenuItem
   { Header=label, IsEnabled=!string.IsNullOrWhiteSpace(text), Command=new AsyncRelayCommand(()=>R2ShellView.CopyTextAsync(list,text)) });
   string title=row.Name;
   string artistPrefix=row.Singer+" - ";
   if(row.IsProviderTrack&&!string.IsNullOrWhiteSpace(row.Singer)&&title.StartsWith(artistPrefix,StringComparison.OrdinalIgnoreCase))
    title=title[artistPrefix.Length..];
   Copy("复制歌名",title);
   Copy("复制歌手",row.Singer);
   Copy("复制歌名 - 歌手",string.Join(" - ",new[]{title,row.Singer}.Where(text=>!string.IsNullOrWhiteSpace(text))));
   menu.Items.Add(copy);
   if(!row.IsProviderTrack)Add("打开文件所在位置",()=>RevealLocalFile(row));
   }
   if(local||queue||Editable)menu.Items.Add(new Separator());
   if(local){var target=new MenuItem{Header="添加到歌单"};foreach(var pl in player.State.Lists.Where(pl=>pl.IsCustom)){long id=pl.Id;target.Items.Add(new MenuItem{Header=pl.Name,Command=new RelayCommand(()=>player.AddMembership(id,selected))});}if(target.Items.Count==0){var create=new MenuItem{Header="+ 新建歌单"};create.Click+=async(_,_)=>await owner.Host.LocalWorkspace.EditLocalPlaylistAsync(list,0);target.Items.Add(create);}menu.Items.Add(target);
    if(!queue&&!Editable&&selected.All(r=>r.CanRemoveLocally))Add("从列表移除",()=>_=owner.RequestRemoveTracksAsync(selected,list));
   }
   if(queue && list.FindAncestorOfType<R2ShellView>() is { } queueShell)
    queueShell.AddQueueExportAction(menu);
   if(queue)Add("从播放队列移除",()=>{if(BatchMode)SetBatchMode(false);player.Remove(selected);});else if(Editable)Add("从本地歌单移除（不删除文件）",()=>_=owner.RequestRemoveTracksAsync(selected,list));
   if(queue||Editable&&selected.Length==1){Add("上移",()=>MoveSelected(-1),sort==0);Add("下移",()=>MoveSelected(1),sort==0);}if(row.IsQqTrack)
    Program.Log("QQ_ROW_MENU",new { queue, vip=row.NeedsQqVip, items=menu.Items.OfType<MenuItem>().Select(item=>new { label=item.Header?.ToString(), enabled=item.IsEnabled }).ToArray() });
   menu.ShowAt(anchor,atPointer);};
  l.ContextRequested+=(_,e)=>{
   var row=Hit(e.Source)??(!e.TryGetPosition(list,out Avalonia.Point _) ? l.SelectedItem as TrackRow : null);
   if(row==null)return;
   ShowRowMenu(row,list,true);e.Handled=true;
  };

  l.AddHandler(InputElement.PointerPressedEvent,(_,e)=>{if(BatchMode||!(queue||Editable)||sort!=0||FromButton(e.Source)||!e.GetCurrentPoint(l).Properties.IsLeftButtonPressed)return;var row=Hit(e.Source);if(row==null)return;Cancel();dragging=row;origin=e.GetPosition(l);snapshot=Items().Select(r=>r.Identity).ToArray();pointer=e.Pointer;},Avalonia.Interactivity.RoutingStrategies.Bubble,handledEventsToo:true);
  // Batch mode: a plain left click toggles the row's checkbox state (Ctrl/Shift keep
  // the default multi-select behaviour for range/interval selection).
  l.AddHandler(InputElement.PointerPressedEvent,(_,e)=>{if(!BatchMode||e.KeyModifiers!=KeyModifiers.None||FromButton(e.Source))return;if(!e.GetCurrentPoint(l).Properties.IsLeftButtonPressed)return;var row=Hit(e.Source);if(row==null||(!queue&&!row.CanRemoveLocally))return;ToggleRowSelection(row);e.Handled=true;},Avalonia.Interactivity.RoutingStrategies.Tunnel,handledEventsToo:true);
  l.PointerMoved+=(_,e)=>DragMove(e);l.PointerReleased+=(_,_)=>Commit();l.PointerCaptureLost+=(_,_)=>Cancel();l.DetachedFromVisualTree+=(_,_)=>Cancel();
  l.AttachedToVisualTree+=(_,_)=>{if(line.Parent==null&&l.Parent is Grid grid){Grid.SetRow(line,Grid.GetRow(l));grid.Children.Add(line);}};
 }
 static void RevealLocalFile(TrackRow row)
 {
  var path=row.Track.Key;
  if(!Path.IsPathFullyQualified(path)||!File.Exists(path))return;
  try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\""+path+"\"") { UseShellExecute=false }); }
  catch(System.ComponentModel.Win32Exception error) { Program.Log("R2_REVEAL_LOCAL_FAILED",new { type=error.GetType().Name }); }
 }
 IEnumerable<TrackRow> Rows()=>list.ItemsSource as IEnumerable<TrackRow> ?? list.Items.OfType<TrackRow>();
 TrackRow[] Items()=>Rows().ToArray();public TrackRow[] Selected(){var set=list.SelectedItems?.OfType<TrackRow>().ToHashSet()??[];return Rows().Where(set.Contains).ToArray();}
 static bool FromButton(object? source)=>source is Button||source is Control c&&c.GetVisualAncestors().OfType<Button>().Any();
 static TrackRow? Hit(object? source){if(source is not Control c)return null;return (c as ListBoxItem??c.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault())?.Content as TrackRow;}
 public void SetRows(TrackRow[] rows){if(original.SequenceEqual(rows))return;original=rows;Display(Sorted());}
 void Display(TrackRow[] rows)
 {
  using var timing=new ListEventMeter(queue?"queueItemsRefresh":"playlistItemsRefresh",rows.Length);
  var state=CaptureView();
  publishing=true;
  try
  {
   if((queue||UseIncrementalItems)&&queueItems!=null&&ReferenceEquals(list.ItemsSource,queueItems))
   {
    int start=0,endOld=queueItems.Count,endNew=rows.Length;
    while(start<endOld&&start<endNew&&ReferenceEquals(queueItems[start],rows[start])) start++;
    while(endOld>start&&endNew>start&&ReferenceEquals(queueItems[endOld-1],rows[endNew-1]))
    {
     endOld--;
     endNew--;
    }
    if(endOld>start) queueItems.RemoveRange(start,endOld-start);
    if(endNew>start) queueItems.InsertRange(start,new ArraySegment<TrackRow>(rows,start,endNew-start));
   }
   else
   {
    list.ItemsSource=queue||UseIncrementalItems?(queueItems=new AvaloniaList<TrackRow>(rows)):rows;
   }
  }
  finally{publishing=false;}
  if(queue&&BatchMode)
  {
   if(rows.Length==0)SetBatchMode(false);
   else SyncBatchRows();
  }
  RestoreView(state);
  if(queue&&BatchMode)SyncSelectionCount();
  if(!queue)RefreshCurrentState();
 }
 private ScrollViewer? Scroller=>list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
 internal ViewState CaptureView()=>new(pendingOffset??Scroller?.Offset??default,
     list.SelectedItems?.OfType<TrackRow>().Select(row=>row.Identity).ToHashSet()??[]);
 internal void RestoreView(ViewState state)
 {
  CancelFollow();
  list.SelectedItems?.Clear();
  if(state.Selected.Count>0)
   foreach(var row in list.Items.OfType<TrackRow>())
    if(state.Selected.Contains(row.Identity))list.SelectedItems?.Add(row);
  var request=scrollRequest;
  pendingOffset=state.Offset;
  Dispatcher.UIThread.Post(()=>{
   if(request!=scrollRequest)return;
   if(Scroller is { } scroll)scroll.Offset=state.Offset;
   pendingOffset=null;
  },DispatcherPriority.Loaded);
 }
 // Index displayed order, including repeated playlist members. Queue rows instead
 // follow the exact entry id and are refreshed by CorePresentation.
 private Dictionary<string,int>? firstBySong;
 private Dictionary<int,int>? nextOccurrence;

 private int FirstOccurrence(string? identity)
 {
  if(identity is null)return -1;
  if(firstBySong is null)
  {
   firstBySong=new(list.Items.Count,StringComparer.Ordinal);
   for(int i=list.Items.Count-1;i>=0;i--)
   {
    if(list.Items[i] is not TrackRow row)continue;
    if(firstBySong.TryGetValue(row.CatalogIdentity,out int next))
     (nextOccurrence??=[]).Add(i,next);
    firstBySong[row.CatalogIdentity]=i;
   }
  }
  return firstBySong.GetValueOrDefault(identity,-1);
 }

 private int PlayingOccurrence(string? key)
 {
  int index=FirstOccurrence(key);
  while(index>=0)
  {
   if(list.Items[index] is TrackRow row && row.IsCurrent)return index;
   if(nextOccurrence==null||!nextOccurrence.TryGetValue(index,out index))break;
  }
  return -1;
 }

 private int CurrentIndex()
 {
  if(player.State.CurrentEntryId==Guid.Empty)return -1;
  if(!queue)return PlayingOccurrence(player.DisplayedPlayingSong?.CatalogIdentity);
  for(int i=0;i<list.Items.Count;i++)
   if(list.Items[i] is TrackRow row && row.IsCurrent)return i;
  return -1;
 }

 internal void CollectPlaybackChanges(string? previous,string? current,HashSet<TrackRow> changed)
 {
  if(previous!=current)Collect(FirstOccurrence(previous));
  var index=FirstOccurrence(current);
  Collect(index);
  SetCurrentPresence(PlayingOccurrence(current));

  void Collect(int i)
  {
   while(i>=0)
   {
    changed.Add((TrackRow)list.Items[i]!);
    if(nextOccurrence is null||!nextOccurrence.TryGetValue(i,out i))break;
   }
  }
 }

 private void SetCurrentPresence(int index)
 {
  if(currentListIndex!=index)
  {
   currentListIndex=index;
   OnPropertyChanged(nameof(CurrentListPosition));
  }
  bool present=index>=0;
  if(HasCurrentTrack==present)return;
  HasCurrentTrack=present;
  OnPropertyChanged(nameof(ListPlayback));
 }

 public void RefreshCurrentState()=>SetCurrentPresence(CurrentIndex());
 private static bool OnScrollBar(object? source)=>source is Visual visual &&
     (visual is ScrollBar||visual.FindAncestorOfType<ScrollBar>()!=null);
 private void MarkManualScroll()
 {
  manualBrowse=true;
  SuspendFollow();
 }
 internal void SuspendFollow()
 {
  browseRevision++;
  CancelFollow();
 }
 internal void CancelFollow()
 {
  scrollRequest++;
  pendingOffset=null;
  followTimer.Stop();
  scrollStep=null;
 }
 private bool searching;
 internal void SetSearching(bool value)
 {
  if(searching==value)return;
  searching=value;
  if(value)CancelFollow();
 }
 internal void FollowCurrent(bool firstOpen=false)
 {
  if(firstOpen)
  {
   browseRevision++;
   manualBrowse=false;
  }
  if(BatchMode||Dragging||searching||manualBrowse)return;
  QueueFollow();
 }
 internal void RestoreSongView(ViewState saved)
 {
  RestoreView(saved);
  FollowCurrent(firstOpen:true);
 }
 private void QueueFollow()
 {
  var entry=player.State.CurrentEntryId;
  if(entry==Guid.Empty)return;
  // Let a pending view restore finish before using its scroll offset as our starting point.
  var request=scrollRequest;
  Dispatcher.UIThread.Post(()=>{
   if(request!=scrollRequest||player.State.CurrentEntryId!=entry||!CanFollow()||Scroller is not { } scroll)return;
   using var timing=new ListEventMeter(queue?"queueFollowLocate":"playlistFollowLocate",list.Items.Count);
   int index=CurrentIndex();
   if(index<0||scroll.Viewport.Height<=0)return;
   var pitch=queue?DesignTokens.QueueRowHeight:DesignTokens.SongRowHeight;
   var rowTop=index*pitch;
   if(list.ContainerFromIndex(index) is Control row&&row.TranslatePoint(default,scroll) is { } at)
    rowTop=scroll.Offset.Y+at.Y;
   var from=scroll.Offset.Y;
   var target=Math.Clamp(rowTop+(pitch-scroll.Viewport.Height)/2,0,Math.Max(0,scroll.Extent.Height-scroll.Viewport.Height));
   if(Math.Abs(from-target)<1)return;
   CancelFollow();
   if(DesignTokens.ShaderDegrade)
   {
    scroll.Offset=new Vector(scroll.Offset.X,target);
    return;
   }
   // Skip the middle of long jumps, then ease through the last half viewport.
   if(Math.Abs(target-from)>scroll.Viewport.Height*2)
   {
    from=target-Math.Sign(target-from)*scroll.Viewport.Height*0.5;
    scroll.Offset=new Vector(scroll.Offset.X,from);
   }
   var start=Stopwatch.GetTimestamp();
   var duration=DesignTokens.MotionSpatialDefault.Duration;
   scrollStep=()=>{
    if(player.State.CurrentEntryId!=entry||!CanFollow()){CancelFollow();return;}
    var t=Math.Clamp(Stopwatch.GetElapsedTime(start)/duration,0,1);
    scroll.Offset=new Vector(scroll.Offset.X,from+(target-from)*DesignTokens.MotionSpatialDefault.Curve.Ease(t));
    if(t>=1)CancelFollow();
   };
   followTimer.Start();
  },DispatcherPriority.Loaded);
 }
 private bool CanFollow()
 {
  if(BatchMode||searching||Dragging||manualBrowse||!list.IsEffectivelyVisible||!list.IsAttachedToVisualTree())return false;
  return list.FindAncestorOfType<R2ShellView>() is not { } shell || shell.IsPlaybackListExposed(queue);
 }
 TrackRow[] Sorted()=>sort==0?original:sort==1?original.OrderBy(r=>Value(r,field),StringComparer.CurrentCultureIgnoreCase).ToArray():original.OrderByDescending(r=>Value(r,field),StringComparer.CurrentCultureIgnoreCase).ToArray();
 static string Value(TrackRow r,string key)=>key=="artist"?r.Singer:key=="album"?r.AlbumName:r.Name;
 public void Sort(string key){sort=field==key?(sort+1)%3:1;field=key;Display(Sorted());RefreshCurrentState();SetStatus();}
 void SetStatus(){StatusText=sort==0?(queue||owner.Local||P2AWorkspace.M223Normal?"默认顺序 · 单击选择，双击播放":"默认顺序 · 单击选择 · 只读"):(field=="title"?"歌曲":field=="artist"?"歌手":"专辑")+(sort==1?"升序":"降序")+(queue||Editable?" · 恢复默认顺序后可拖动":" · 仅调整当前视图");OnPropertyChanged(nameof(StatusText));}
 void MoveSelected(int delta){if(sort!=0||!queue&&Selected().Length!=1)return;
  if(queue&&Program.Desktop){player.MoveQueueSelection(Selected(),delta);return;}
  var rows=Items();if(list.SelectedItem is not TrackRow row)return;int index=Array.IndexOf(rows,row);int to=Math.Clamp(index+delta,0,rows.Length-1);player.Move(row,rows[to]);}
 void SetBatchMode(bool enabled)
 {
  if(enabled&&!BatchAvailable)return;
  if(BatchMode==enabled)return;
  BatchMode=enabled;
  if(enabled){ Cancel(); CancelFollow(); list.SelectionMode=SelectionMode.Multiple; }
  else list.SelectedItems?.Clear();
  SyncBatchRows();
  SyncSelectionCount();
  OnPropertyChanged(nameof(BatchAvailable));
 }
 void ToggleRowSelection(TrackRow row)
 {
  var selection=list.SelectedItems;
  if(selection==null)return;
  if(selection.Contains(row)) selection.Remove(row);
  else selection.Add(row);
 }
 void SyncSelectionCount()
 {
  SelectedCount=list.SelectedItems?.Count??0;
  OnPropertyChanged(nameof(HasSelection));
  OnPropertyChanged(nameof(SelectedCountLabel));
  OnPropertyChanged(nameof(AllSelected));
  OnPropertyChanged(nameof(SelectAllLabel));
 }
 void SyncBatchRows(){ var on=BatchMode; foreach(var row in Rows()) if(row.IsBatchMode!=on) row.IsBatchMode=on; }
 async Task DeleteSelectedAsync()
 {
  var rows=Selected();
  if(rows.Length==0)return;
  if(queue){SetBatchMode(false);player.Remove(rows);return;}
  if(await owner.RequestRemoveTracksAsync(rows,list)) SetBatchMode(false);
 }
 public void Cancel(){dragging=null;target=null;moved=false;var old=pointer;pointer=null;old?.Capture(null);line.IsVisible=false;}
 void DragMove(PointerEventArgs e){if(dragging==null)return;var point=e.GetPosition(list);if(!moved){if(Math.Abs(point.Y-origin.Y)<7)return;moved=true;MarkManualScroll();pointer?.Capture(list);ignoreDouble=DateTime.UtcNow.AddMilliseconds(350);}if(point.X<0||point.X>list.Bounds.Width||point.Y<0||point.Y>list.Bounds.Height){target=null;line.IsVisible=false;return;}var scroll=Scroller;if(scroll!=null&&(point.Y<28||point.Y>list.Bounds.Height-28)){MarkManualScroll();scroll.Offset=new Vector(scroll.Offset.X,Math.Clamp(scroll.Offset.Y+(point.Y<28?-16:16),0,Math.Max(0,scroll.Extent.Height-scroll.Viewport.Height)));}
  target=null;line.IsVisible=false;foreach(var row in list.GetVisualDescendants().OfType<ListBoxItem>()){var at=row.TranslatePoint(default,list);if(at!=null&&point.Y>=at.Value.Y&&point.Y<at.Value.Y+row.Bounds.Height&&row.Content is TrackRow item){target=item;var down=Array.IndexOf(snapshot,item.Identity)>Array.IndexOf(snapshot,dragging.Identity);line.Margin=new Thickness(6,Math.Clamp(at.Value.Y+(down?row.Bounds.Height:0),0,list.Bounds.Height-2),6,0);line.IsVisible=item.Identity!=dragging.Identity;break;}}
 }
 void Commit(){var source=dragging;var to=target;bool valid=moved&&source!=null&&to!=null&&snapshot.SequenceEqual(Items().Select(r=>r.Identity));Cancel();if(valid&&source!.Identity!=to!.Identity)player.Move(source,to);}
}
