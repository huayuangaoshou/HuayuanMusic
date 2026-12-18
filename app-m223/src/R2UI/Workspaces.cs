using HuayuanMusic.Provider.Contracts;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Animation;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Windows.Input;
namespace HuayuanPreview.R2;
public sealed record R2Page(string DisplayName,Control View);
internal enum WorkspaceKind { Local, Kugou, Netease, Qq }
public sealed partial class WorkspaceState:ObservableObject {
 public ShellModel Host {get;}
 private readonly WorkspaceKind kind;
 public bool Local=>kind==WorkspaceKind.Local;
 public bool Allowed=>Local;
 public bool IsKugou=>kind==WorkspaceKind.Kugou;
 public bool IsNetease=>kind==WorkspaceKind.Netease;
 public bool IsQq=>kind==WorkspaceKind.Qq;
 public string Name=>Local?"本地音乐":IsNetease?"网易云音乐":IsQq?"QQ 音乐":"酷狗概念版";
 public List<R2Page> Pages {get;}=[];public Dictionary<R2Page,ListBox> Lists {get;}=[];private readonly Stack<BrowsePoint> back = new();
 private readonly record struct SongViewKey(R2Page Page, string? CollectionId);
 private readonly Dictionary<SongViewKey,InteractionController.ViewState> positions=[];
 private SongViewKey? onlineListKey;
 public R2Page CurrentPage {get;private set;}=null!;public R2Page DetailPage {get;}public R2Page SearchPage {get;}public R2Page QueuePage {get;}public R2Page CatalogPage {get;}
 public long SelectedPlaylistId {get;private set;}public int PageNumber {get;private set;}
 string search="";public string SearchTerm {get=>search;set=>SetProperty(ref search,value);}
 public Control Root {get;}
 public Control Navigation {get;}
 private readonly StackPanel playlistNav = new() { Spacing = 2 };
 private readonly Dictionary<Button, R2Page> navPages = [];
 private readonly Dictionary<Button, long> navPlaylists = [];
 private readonly Stack<BrowsePoint> forward = new();
 private sealed record BrowsePoint(R2Page Page, long Playlist, string Filter, string? QqCollectionMid);
 private readonly ContentControl hero = new();
 private StackPanel? libraryTools;
 private TextBlock? libraryCount;
 private R2Page? lyricsPage, pluginPage;
 private R2Page? filterPage;
 public string FilterText { get; private set; } = "";
 readonly ContentControl content=new();readonly TextBlock heading=new(){Margin=new Thickness(0,0,0,4)};readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};readonly WrapPanel gallery=new(){ItemWidth=188};
 readonly Dictionary<string,TrackRow> rowViews=[];PlaybackSnapshot? previous;readonly R2Page? favoritesPage,historyPage;
 private CoreTrack[]? catalogSource;
 private TrackRow[] localRows = [];
 private TrackRow[] CatalogRows
 {
  get
  {
   if(!Local) return conceptRows;
   var source=Host.Player.State.Tracks;
   if(ReferenceEquals(source,catalogSource)) return localRows;
   localRows=source.Where(t=>!t.Key.StartsWith("kugou-concept:",StringComparison.Ordinal)&&!t.Key.StartsWith(CorePlaybackAdapter.NeteasePrefix,StringComparison.Ordinal)&&!t.Key.StartsWith(CorePlaybackAdapter.QqPrefix,StringComparison.Ordinal)).Select(t=>Row(t)).ToArray();
   catalogSource=source;
   return localRows;
  }
 }
 TrackRow[] conceptRows=[];
 PlatformPlaylistSnapshot? displayedSnapshot;
 string? providerPlaylistId;
 readonly R2Page galleryPage;
 readonly StateViews galleryEmpty = new();
 readonly Button prevPage=new(){Content="上一页"}, nextPage=new(){Content="下一页"};
 readonly StackPanel searchPanelHost;
 public WorkspaceState(ShellModel host,bool local):this(host,local?WorkspaceKind.Local:WorkspaceKind.Kugou){}
 internal WorkspaceState(ShellModel host,WorkspaceKind kind){Host=host;this.kind=kind;
  var nav=new StackPanel{Spacing=4,Margin=new Thickness(0)};
  Navigation = nav;
  heading.Classes.Add("track-title");
  heading.FontWeight = FontWeight.SemiBold;
  heading.LineHeight = DesignTokens.FontXl * DesignTokens.LineHeightTitle; // R11 大标题行高 1.08
  heading.Margin = new Thickness(0, 0, 0, 28); // R10 大标题下缘 margin 28px
  status.Classes.Add("muted");
  status.FontSize = DesignTokens.FontSm; // R10 副标题 14px
  status.IsVisible = !Program.Desktop;
  status.Margin = new Thickness(0,0,0,4);
  var area=new Grid{RowDefinitions=new RowDefinitions("Auto,Auto,*"),Margin=new Thickness(DesignTokens.ContentPadSideMin,DesignTokens.ContentPadTop,DesignTokens.ContentPadSideMin,DesignTokens.ContentPadBottom)};
  area.Children.Add(heading);Grid.SetRow(status,1);area.Children.Add(status);Grid.SetRow(content,2);area.Children.Add(content);
  // 工作区跟随窗口伸缩，左右留白由内容网格统一控制。
  Root = new Border { HorizontalAlignment = HorizontalAlignment.Stretch, Child = area };
  if(IsNetease)
  {
   (CatalogPage,DetailPage,SearchPage,QueuePage,galleryPage)=InitializeNetease(nav);
   searchPanelHost=new StackPanel();
   Navigate(CatalogPage,false);
   return;
  }
  if(IsQq)
  {
   (CatalogPage,DetailPage,SearchPage,QueuePage,galleryPage)=InitializeQq(nav);
   searchPanelHost=new StackPanel();
   Navigate(CatalogPage,false);
   return;
  }
  if(Local && Program.Desktop)
  {
   home = new R2Page("音乐首页",new ScrollViewer { Content=highlights });
   AddNav(nav,home);
   libraryCount = new TextBlock { Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center };
   var folders = new Button { Classes = { "glass-pill" }, Content = "管理音乐文件夹" };
   folders.Click += (_, _) => OpenFolderManager();
   libraryTools = new StackPanel
   {
    Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Right,
    VerticalAlignment = VerticalAlignment.Top, IsVisible = false, Children = { libraryCount, folders }
   };
   area.Children.Add(libraryTools);
  }
  if(Program.Desktop) AddDesktopNavigation(nav);
  if (Local && Program.Desktop)
  {
   var import = new Button { Content = "添加本地音乐", Classes = { "nav" } };
   import.Click += async (_, _) =>
   {
    if (TopLevel.GetTopLevel(import) is not { } top)
     return;
    var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
    {
     Title = "选择音乐文件",
     AllowMultiple = true,
     FileTypeFilter = [new FilePickerFileType("音乐文件") { Patterns = ["*.mp3", "*.flac", "*.wav", "*.m4a", "*.ogg", "*.opus", "*.aac"] }]
    });
    var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
    if (paths.Length > 0)
     Host.Player.Import(paths);
   };
   nav.Children.Add(import);
  }
  CatalogPage=SongPage(Local?"本地曲库":"已同步曲目",CatalogRows,Local);AddNav(nav,CatalogPage);
  var cardBody=new StackPanel{Spacing=8};
  if(Local&&Program.Desktop)cardBody.Children.Add(NewPlaylistButton());
  if (!Local) UpdateGalleryState();
  cardBody.Children.Add(gallery);
  cardBody.Children.Add(galleryEmpty);
  galleryPage=new R2Page("歌单",new ScrollViewer{Content=cardBody});AddNav(nav,galleryPage);
  DetailPage=SongPage("歌单详情",[],Local);Pages.Add(DetailPage);var panel=(Grid)DetailPage.View;panel.RowDefinitions.Insert(0,new RowDefinition(GridLength.Auto));foreach(var child in panel.Children)Grid.SetRow(child,Grid.GetRow(child)+1);panel.Children.Add(hero);panel.RowDefinitions.Add(new RowDefinition(GridLength.Auto));var paging=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};prevPage.Click+=(_,_)=>SetPage(PageNumber-1);nextPage.Click+=(_,_)=>SetPage(PageNumber+1);paging.Children.Add(prevPage);paging.Children.Add(nextPage);
  if(P2AWorkspace.M212SnapshotPreview&&!Local){
   var jumpBox=new TextBox{PlaceholderText="歌单成员序号",Width=128};
   Avalonia.Automation.AutomationProperties.SetName(jumpBox,"歌单成员序号");
   var jumpButton=new Button{Content="定位记录"};
   jumpButton.Click+=(_,_)=>{
    var playlist=displayedSnapshot?.Playlists.FirstOrDefault(p=>p.ProviderPlaylistId==providerPlaylistId);
    if(playlist==null||!int.TryParse(jumpBox.Text,out int ordinal)||
       ordinal<1||ordinal>playlist.Tracks.Count){
      status.Text="请输入当前歌单内有效的成员序号";return;
    }
    SetPage((ordinal-1)/50);
    Dispatcher.UIThread.Post(()=>{
      var scroller=Lists[DetailPage].GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
      if(scroller!=null)scroller.Offset=new Vector(scroller.Offset.X,Math.Max(0,((ordinal-1)%50-1)*44));
    },DispatcherPriority.Loaded);
   };
   paging.Children.Add(jumpBox);paging.Children.Add(jumpButton);
  }
  Grid.SetRow(paging,3);panel.Children.Add(paging);
  SearchPage=SongPage("搜索结果",CatalogRows);Pages.Add(SearchPage);
  searchPanelHost=new StackPanel();
  if(Local){favoritesPage=SongPage("收藏",[]);historyPage=SongPage("历史",[]);AddNav(nav,favoritesPage);AddNav(nav,historyPage);}
  var lyrics=new StackPanel{Spacing=16,Margin=new Thickness(24)};var title=new TextBlock{FontSize=22};title.DataContext=host.Player;title.Bind(TextBlock.TextProperty,new Binding("DisplayedPlayingSong.Name"));lyrics.Children.Add(title);var lines=new ItemsControl();lines.DataContext=host.Player;lines.Bind(ItemsControl.ItemsSourceProperty,new Binding("State.Lyrics"));lines.ItemTemplate=new FuncDataTemplate<CoreLyric>((l,_)=>new TextBlock{Text=l!.Text,FontSize=17,TextWrapping=TextWrapping.Wrap});lyrics.Children.Add(lines);lyricsPage=new R2Page("歌词",new ScrollViewer{Content=lyrics});if(!Program.Desktop)AddNav(nav,lyricsPage);
  QueuePage=new R2Page("混合队列",new QueuePreview{DataContext=host});if(!Program.Desktop)AddNav(nav,QueuePage);
  if(!Local){AddNav(nav,new R2Page("我的账号",Host.Concept.AccountPage));Host.Concept.Changed+=RefreshConcept;RefreshConcept();}
  var playlistHeading = new StackPanel { Orientation=Orientation.Horizontal, Spacing=6, Margin=new Thickness(8,10,0,4) };
  playlistHeading.Children.Add(new TextBlock{Text="我的歌单",Classes={"muted","track-caption"},VerticalAlignment=VerticalAlignment.Center});
  if(Local&&Program.Desktop)playlistHeading.Children.Add(NewPlaylistButton());
  if(!Local&&Program.Desktop)onlineNavigation.Add(playlistHeading);
  nav.Children.Add(playlistHeading);
  nav.Children.Add(playlistNav);
  if(!Local&&Program.Desktop){onlineNavigation.Add(playlistNav);UpdateOnlineNavigation();}
  Navigate(Local?(DesktopPreferences.Behavior.StartLibrary ? CatalogPage : home ?? CatalogPage):Host.Concept.Snapshot!=null?galleryPage:Pages.Single(p=>p.DisplayName=="我的账号"),false);Refresh();
 }
 TrackRow Row(CoreTrack track,long member=0,long list=0){string key=member>0?$"m:{list}:{member}":"t:"+track.Id;if(!rowViews.TryGetValue(key,out var row)||row.Track!=track){row=new TrackRow(track,this,memberId:member,listId:list);rowViews[key]=row;}return row;}
 R2Page SongPage(string title,IEnumerable<TrackRow> rows,bool batchDeletable=false){var list=new ListBox{ItemsPanel=new FuncTemplate<Panel?>(()=>new VirtualizingStackPanel())};list.Classes.Add("songs");list.Styles.Add(new Style(s=>s.OfType<ListBoxItem>()){Setters={new Setter(ListBoxItem.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch)}});var grid=new Grid{RowDefinitions=new RowDefinitions("Auto,*")};var header=new SongTableHeader();grid.Children.Add(header);Grid.SetRow(list,1);grid.Children.Add(list);var page=new R2Page(title,grid);Lists.Add(page,list);var interactions=InteractionController.Attach(list,this,Host.Player,false);interactions.BatchDeletable=batchDeletable;header.DataContext=interactions;var empty = MakeSongEmptyState(title);
 grid.Children.Add(empty); Grid.SetRow(empty,1); emptySongPages.Add(page,(header,empty));
 StaggerListEntrance(list);
 interactions.UseIncrementalItems=IsKugou&&Program.Desktop;
 Fill(page,rows);return page;}
 // R11: 列表行进场编排——逐行 +30ms 错峰，最多前 10 行，元素位移 12px + 淡入；余项直接显示。只动 Opacity/RenderTransform。
 void StaggerListEntrance(ListBox list){
  if(!Program.Desktop)return;
  var played=false;
  list.AttachedToVisualTree+=(_,_)=>{
   if(played || DesignTokens.ShaderDegrade || DesktopPreferences.Behavior.MotionLevel==0)return;
   played=true;
   Dispatcher.UIThread.Post(()=>{
    var max=DesignTokens.ChoreoRowMax; // 前 10 行
    var count=Math.Min(list.ItemCount,max);
    for(var index=0;index<count;index++){
     if(list.ContainerFromIndex(index) is not ListBoxItem container)continue;
     var delay=TimeSpan.FromMilliseconds(index*DesignTokens.MotionStaggerStep);
     container.Opacity=0;
     container.RenderTransform=TransformOperations.Parse($"translateY({DesignTokens.ChoreoOffsetPx}px)");
     container.Transitions=new Transitions{
      new DoubleTransition{Delay=delay,Property=Visual.OpacityProperty,Duration=DesignTokens.MotionEffectsFast.Duration,Easing=DesignTokens.EmphasizedDecelerate},
      new TransformOperationsTransition{Delay=delay,Property=Visual.RenderTransformProperty,Duration=DesignTokens.MotionSpatialFast.Duration,Easing=DesignTokens.MotionSpatialFast.Curve}
     };
     // Commit final values immediately so recycled containers never stay transparent.
     container.Opacity=1;
     container.RenderTransform=TransformOperations.Parse("translateY(0px)");
    }
   },DispatcherPriority.Loaded);
  };
 }
 void AddNav(StackPanel nav,R2Page page)
 {
  Pages.Add(page);
  var button=new Button{Content=page.DisplayName,Classes={"nav"}};
  var symbol = page.DisplayName switch
  {
   "音乐首页" => "M2 10L10 3L18 10V18H12V12H8V18H2Z",
   "本地曲库" => "M2 2H5V18H2Z M8 2H11V18H8Z M13 3L16 2L20 17L17 18Z",
   "歌单" => "M1 3H18V5H1Z M1 9H13V11H1Z M1 15H10V17H1Z M14 12L20 15L14 18Z",
   "收藏" => "M10 18C8 16 1 11 1 6C1 1 7 0 10 5C13 0 19 1 19 6C19 11 12 16 10 18Z",
   "历史" => "M10 1A9 9 0 1 1 9.99 1Z M10 3A7 7 0 1 0 10.01 3Z M9 5H11V10L15 12L14 14L9 11Z",
   _ => null
  };
  if(symbol!=null)
  {
   Avalonia.Automation.AutomationProperties.SetName(button,page.DisplayName);
   button.Content=new StackPanel{Orientation=Orientation.Horizontal,Spacing=12,Children={
     new PathIcon{Width=15,Height=15,Data=Geometry.Parse(symbol)},
     new TextBlock{Text=page.DisplayName,VerticalAlignment=VerticalAlignment.Center}}};
  }
  button.Click+=(_,_)=>Navigate(page);
  navPages.Add(button,page);
  if(IsKugou&&Program.Desktop&&page.DisplayName!="我的账号")onlineNavigation.Add(button);
  nav.Children.Add(button);
 }
 private readonly List<Control> onlineNavigation=[];
 private readonly Dictionary<Button,string> discoveryNavigation=[];
 public bool IsWorkspaceFallbackSelected { get; private set; }
 public bool IsLocalFallbackSelected=>Local&&IsWorkspaceFallbackSelected;
 public bool IsKugouFallbackSelected=>IsKugou&&IsWorkspaceFallbackSelected;
 public bool IsNeteaseFallbackSelected=>IsNetease&&IsWorkspaceFallbackSelected;
 public bool IsQqFallbackSelected=>IsQq&&IsWorkspaceFallbackSelected;
 private void UpdateOnlineNavigation()
 {
  foreach(var item in onlineNavigation)item.IsVisible=Host.Concept.Connected;
  if(CurrentPage!=null)HighlightNavigation();
 }
 private readonly Dictionary<R2Page,(Control Header,StateViews Empty)> emptySongPages=[];
 void Fill(R2Page page,IEnumerable<TrackRow> rows)
 {
  var items=rows.ToArray();
  var firstMatch=!InteractionController.For(Lists[page]).HasCurrentTrack;
  for(int index=0;index<items.Length;index++) items[index].Number=index+1;
  InteractionController.For(Lists[page]).SetRows(items);
  if (page == CatalogPage && libraryCount != null) libraryCount.Text = $"{items.Length:N0} 首";
  if(page == CatalogPage && IsKugou && Program.Desktop) UpdateOnlineLibraryState();
  else if(emptySongPages.TryGetValue(page,out var view)){view.Empty.IsVisible=items.Length==0;view.Header.IsVisible=items.Length>0;}
  var controller=InteractionController.For(Lists[page]);
  controller.RefreshCurrentState();
  if(page==SearchPage)controller.IsOnlineSearch=true;
  controller.SetSearching(controller.IsOnlineSearch || (filterPage==page && FilterText.Length>0));
  if(firstMatch&&CurrentPage==page&&controller.HasCurrentTrack)controller.FollowCurrent();
 }
 private string? PlaylistCover(ProviderPlaylist list) =>
  list.CoverUrl ?? list.Tracks.Select(track=>track.CoverUrl).FirstOrDefault(cover=>cover!=null);
 private Control CoverFor(long id,double size)
 {
  if (!Local && displayedSnapshot is { } snapshot && id>=1 && id<=snapshot.Playlists.Count)
   return Host.Concept.Cover(snapshot.AccountKey,PlaylistCover(snapshot.Playlists[(int)id-1]),size);
  var row=Local?LocalMembers(id).FirstOrDefault(track=>track.Track.Cover!=null):null;
  return row==null?ArtworkPlaceholder.Create(size):new TrackArtwork{DisplaySize=size,DataContext=row};
 }
 private void AddPlaylist(long id,string title,int count,bool canPlay,string automationId="",int? position=null)
 {
  var open=new RelayCommand(()=>OpenPlaylist(id));
  var play=canPlay&&count>0?new RelayCommand(()=>PlayPlaylist(id)):null;
  var card=new PlaylistCard{DataContext=new PlaylistCardModel(title,$"{count} 首",CoverFor(id,172),open,automationId,play)};
  var label=new TextBlock{Text=title,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
  var layout=new Grid{ColumnDefinitions=new ColumnDefinitions("28,*"),ColumnSpacing=8};
  layout.Children.Add(CoverFor(id,28));Grid.SetColumn(label,1);layout.Children.Add(label);
  var button=new Button{Classes={"nav"},Content=layout,Command=open,HorizontalContentAlignment=HorizontalAlignment.Stretch};
  Avalonia.Automation.AutomationProperties.SetName(button,title);
  if (Local && Program.Desktop && id > 0)
  {
   var custom=Host.Player.State.Lists.Any(playlist=>playlist.Id==id&&playlist.IsCustom);
   AnchoredMenuFlyout.AttachContext(card,()=>PlaylistMenu(card,false));
   AnchoredMenuFlyout.AttachContext(button,()=>PlaylistMenu(button,custom));
  }
  AnchoredMenuFlyout PlaylistMenu(Control anchor,bool editable)
  {
   var menu=new AnchoredMenuFlyout();
   if(editable)
   {
    menu.AddAction("重命名",()=>EditLocalPlaylistAsync(anchor,id));
    menu.AddAction("删除歌单",()=>EditLocalPlaylistAsync(anchor,id,true));
   }
   menu.AddAction("导出为 m3u",()=>ExportPlaylistAsync(anchor,id,title));
   return menu;
  }
  CueFor(id).Attach(layout,title);
  navPlaylists.Add(button,id);
  var index=position??playlistNav.Children.Count;
  gallery.Children.Insert(index,card);
  playlistNav.Children.Insert(index,button);
 }
 private async Task ExportPlaylistAsync(Control anchor,long id,string title)
 {
  var list=Host.Player.State.Lists.FirstOrDefault(item=>item.Id==id);
  if(list is null){Host.Player.Notify("歌单已不存在");return;}
  var rows=new List<M3uExport.Row>(list.SongIds.Length);
  foreach(var songId in list.SongIds)
  {
   var item=Host.Adapter.LocalItem(songId);
   rows.Add(new M3uExport.Row(item?.Name??"未知曲目",item?.Singer??"",item?.DurationSeconds??0,item?.LocalFilePath,item?.LocalSourceType));
  }
  await M3uExport.ExportAsync(anchor,title,rows,Host.Player.Notify);
 }
 private TrackRow[] LocalMembers(long id)
 {
  var list=Host.Player.State.Lists.FirstOrDefault(item=>item.Id==id);
  if(list==null)return [];
  var tracks=Host.Player.State.Tracks.ToDictionary(track=>track.Id);
  return list.SongIds.Select((trackId,index)=>tracks.TryGetValue(trackId,out var track)
   ?FromPlaylist(list.EntryIds?[index] is >0 ? Row(track,list.EntryIds[index],id) : new TrackRow(track,this,listId:id){SourcePosition=index+1},id):null).OfType<TrackRow>().ToArray();
 }
 private TrackRow[] ProviderMembers(long id)
 {
  if(displayedSnapshot is not { } snapshot || id<1 || id>snapshot.Playlists.Count)return [];
  var playlist=snapshot.Playlists[(int)id-1];
  return playlist.Tracks.Select((track,index)=>FromPlaylistPosition(ConceptRow(track,
   $"kugou-concept:{snapshot.AccountKey}:{playlist.ProviderPlaylistId}:{index}:{track.ProviderTrackId}"),id,index)).ToArray();
 }
 private void PlayPlaylist(long id) => Host.Player.PlayAll(Local?LocalMembers(id):ProviderMembers(id));
 private void UpdateHero(string title,int count)
 {
  var cover=new Border{Width=172,Height=172,VerticalAlignment=VerticalAlignment.Center,CornerRadius=new CornerRadius(12),BoxShadow=BoxShadows.Parse("0 6 18 0 #25000000"),Child=CoverFor(SelectedPlaylistId,172)};
  var play=new Button{Classes={"primary"},Padding=new Thickness(18,8),HorizontalAlignment=HorizontalAlignment.Left,
   IsEnabled=count>0&&(Local||Host.Concept.Connected),Command=new RelayCommand(()=>PlayPlaylist(SelectedPlaylistId))};
  play.Content=new StackPanel{Orientation=Orientation.Horizontal,Spacing=7,VerticalAlignment=VerticalAlignment.Center,Children={
   new PathIcon{Width=13,Height=13,Data=Geometry.Parse("M4,2 L16,9 L4,16 Z"),Foreground=Brushes.White,VerticalAlignment=VerticalAlignment.Center},
   new TextBlock{Text="播放全部",Foreground=Brushes.White,FontWeight=FontWeight.SemiBold,VerticalAlignment=VerticalAlignment.Center}}};
  var filter=new TextBox{PlaceholderText="筛选歌单内曲目",Text=FilterText,Width=186,Classes={"search-capsule"}};
  filter.TextChanged+=(_,_)=>ApplyFilter(filter.Text??"");
  var compact=new Button{Classes={"glass-pill"},Content="收起详情"};
  var headingRow=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=10};
  headingRow.Children.Add(new SelectableTextBlock{Text=Local?"本地歌单":"在线歌单",Classes={"muted","track-caption"},VerticalAlignment=VerticalAlignment.Center});
  Grid.SetColumn(compact,1);
  headingRow.Children.Add(compact);
  var summary=new TextBlock{Text=$"{count} 首曲目",Classes={"muted"}};
  var actions=new WrapPanel{Orientation=Orientation.Horizontal,Children={play,filter}};
  var meta=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Spacing=7,Children={
   headingRow,
   new SelectableTextBlock{Text=title,Classes={"track-title"},FontWeight=FontWeight.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis},
   summary,actions}};
  if(Local&&Program.Desktop&&Host.Player.State.Lists.FirstOrDefault(list=>list.Id==SelectedPlaylistId) is { IsCustom:true } customList)
  {
   var deletePlaylist=new Button{Content="删除歌单",Classes={"glass-pill"},HorizontalAlignment=HorizontalAlignment.Left};
   deletePlaylist.Click+=async (_,_)=>await EditLocalPlaylistAsync(deletePlaylist,customList.Id,true);
   actions.Children.Add(deletePlaylist);
  }
  if(Local && count>0)
  {
   var songs=LocalMembers(SelectedPlaylistId);
   var span=TimeSpan.FromSeconds(songs.Sum(s=>Math.Max(0,s.Track.Duration)));
   var duration=span.TotalHours>=1 ? $"{(int)span.TotalHours} 小时 {span.Minutes} 分钟"
    : span.TotalMinutes>=1 ? $"{span.Minutes} 分钟" : $"{span.Seconds} 秒";
   if(span>TimeSpan.Zero)summary.Text=$"{count} 首曲目   ·   {duration}";
   var random=new Button{Content="随机播放",Classes={"glass-pill"}};
   random.Click+=(_,_)=>Host.Player.PlayAll(LocalMembers(SelectedPlaylistId).OrderBy(_=>Random.Shared.Next()).ToArray());
   actions.Children.Insert(1,random);
  }
  foreach(var action in actions.Children)
  {
   action.Margin=new Thickness(0,4,10,4);
   action.VerticalAlignment=VerticalAlignment.Center;
  }
  var grid=new Grid{ColumnDefinitions=new ColumnDefinitions("172,*"),ColumnSpacing=24};
  grid.Children.Add(cover);Grid.SetColumn(meta,1);grid.Children.Add(meta);
  var summaryBar=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto,Auto"),ColumnSpacing=12,IsVisible=false};
  summaryBar.Children.Add(new TextBlock{Text=title,FontSize=18,FontWeight=FontWeight.SemiBold,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis});
  var resume=new Button{Classes={"primary"},Content="播放全部",Command=play.Command,IsEnabled=play.IsEnabled};
  var expand=new Button{Classes={"glass-pill"},Content="展开详情"};
  Grid.SetColumn(resume,1);Grid.SetColumn(expand,2);
  summaryBar.Children.Add(resume);summaryBar.Children.Add(expand);
  var card=new Border{Classes={"collection"},Child=new Grid{Children={grid,summaryBar}}};
  void Collapse(bool folded){grid.IsVisible=!folded;summaryBar.IsVisible=folded;}
  compact.Click+=(_,_)=>Collapse(true);
  expand.Click+=(_,_)=>Collapse(false);
  TintCollection(card,cover);
  hero.Content=card;
  playlistIntroRequest?.Cancel();
  if(Program.Desktop&&!Local&&Host.Concept.Connected&&displayedSnapshot is { } snapshot&&SelectedPlaylistId>0&&SelectedPlaylistId<=snapshot.Playlists.Count)
  {
   var intro = new SelectableTextBlock { Classes={"muted"}, FontSize=12, TextWrapping=TextWrapping.Wrap, MaxLines=3, IsVisible=false };
   meta.Children.Insert(meta.Children.IndexOf(actions),intro);
   _=LoadPlaylistIntroAsync(snapshot.Playlists[(int)SelectedPlaylistId-1].ProviderPlaylistId,intro);
  }
 }
 CancellationTokenSource? playlistIntroRequest;
 async Task LoadPlaylistIntroAsync(string id,SelectableTextBlock label)
 {
  using var request=new CancellationTokenSource();
  playlistIntroRequest=request;
  try
  {
   var text=await Host.Concept.DesktopCall((g,ct)=>g.ReadDesktopPlaylistIntroAsync(id,ct),request.Token);
   if(!request.IsCancellationRequested&&!string.IsNullOrWhiteSpace(text)){label.Text=text;label.IsVisible=true;}
  }
  catch(OperationCanceledException){}
  catch(Exception error)
  { Program.Log("R2_PLAYLIST_INTRO_UNAVAILABLE",new{type=error.GetType().Name}); }
  finally{if(ReferenceEquals(playlistIntroRequest,request))playlistIntroRequest=null;}
 }
 TrackRow ConceptRow(ProviderTrackRef track,string key)=>new(
  new CoreTrack(-1,key,track.Title,track.Artist,track.Album,Host.Concept.CatalogDuration(track.ProviderTrackId),track.CoverUrl),this);
 void RefreshConcept(){
  UpdateOnlineNavigation();
  UpdateGalleryState();
  UpdateOnlineLibraryState();
  status.Text=Host.Concept.Summary;searchPanelHost.IsVisible=Host.Concept.Connected&&!P2AWorkspace.RealReadOnly&&!M219RStartup.Active;
  if(!Host.Concept.Connected)Fill(SearchPage,[]);
  var next=Host.Concept.Snapshot;
  if(ReferenceEquals(displayedSnapshot,next))
  {
   // Session consent can change without replacing the immutable playlist
   // snapshot. Refresh row access so Play/Add buttons update immediately.
   if(!Local&&(Program.Desktop||P2AWorkspace.M210ConsentQueueUi))
   {
    if(P2AWorkspace.M223Normal)
    {
     foreach(var page in new[]{CatalogPage,DetailPage,SearchPage})
      foreach(var row in Lists[page].Items.OfType<TrackRow>())row.RefreshAccess();
    }
    else { Fill(CatalogPage,conceptRows);SetPage(PageNumber); }
   }
   return;
  }
  var accountChanged=displayedSnapshot?.AccountKey!=next?.AccountKey;
  if(accountChanged){providerPlaylistId=null;SelectedPlaylistId=0;PageNumber=0;SearchTerm="";positions.Clear();onlineListKey=null;back.Clear();forward.Clear();Fill(SearchPage,[]);if(CurrentPage==DetailPage||CurrentPage==SearchPage)Navigate(galleryPage,false);}
  var previousPlaylists=displayedSnapshot?.Playlists??[];
  displayedSnapshot=next;
  var playlists=next?.Playlists??[];
  var oldRows=conceptRows.ToDictionary(row=>row.Track.Key,StringComparer.Ordinal);
  conceptRows=playlists.SelectMany(p=>p.Tracks).DistinctBy(t=>t.ProviderTrackId)
    .Select(t=>{
     var row=ConceptRow(t,"kugou-concept:"+next!.AccountKey+":"+t.ProviderTrackId);
     return oldRows.TryGetValue(row.Track.Key,out var old)&&old.Track==row.Track?old:row;
    }).ToArray();
  if(!accountChanged&&providerPlaylistId is not null)
  {
   SelectedPlaylistId=playlists.ToList().FindIndex(list=>list.ProviderPlaylistId==providerPlaylistId)+1;
   if(SelectedPlaylistId==0){providerPlaylistId=null;if(CurrentPage==DetailPage)Navigate(galleryPage,false);}
  }
  Fill(CatalogPage,conceptRows);SetPage(PageNumber);
  for(int i=0;i<playlists.Count;i++){
   var list=playlists[i];var id=i+1;
   if(i<previousPlaylists.Count&&i<playlistNav.Children.Count)
   {
    var old=previousPlaylists[i];
    if(!accountChanged&&old.ProviderPlaylistId==list.ProviderPlaylistId&&old.Name==list.Name&&
       old.Tracks.Count==list.Tracks.Count&&PlaylistCover(old)==PlaylistCover(list))continue;
    RemoveConceptPlaylistAt(i);
   }
   AddPlaylist(id,list.Name,list.Tracks.Count,Host.Concept.Connected,position:i);
  }
  while(playlistNav.Children.Count>playlists.Count)RemoveConceptPlaylistAt(playlistNav.Children.Count-1);
  UpdateGalleryState();
  if (next!=null && accountChanged && CurrentPage?.DisplayName=="我的账号")
   Navigate(galleryPage,false);
  if (CurrentPage!=null) HighlightNavigation();
 }
 private void RemoveConceptPlaylistAt(int index)
 {
  navPlaylists.Remove((Button)playlistNav.Children[index]);
  playlistNav.Children.RemoveAt(index);
  gallery.Children.RemoveAt(index);
 }
 public void Refresh()
 {
  if(!Local)return;
  var state=Host.Player.State;
  bool changed=previous==null||!ReferenceEquals(previous.Tracks,state.Tracks)||!ReferenceEquals(previous.Lists,state.Lists);
  if(changed)
  {
   Fill(CatalogPage,CatalogRows);Fill(SearchPage,CatalogRows.Where(Filter));SetPage(PageNumber);
   gallery.Children.Clear();playlistNav.Children.Clear();navPlaylists.Clear();
   foreach(var list in state.Lists) AddPlaylist(list.Id,list.Name,list.SongIds.Length,true);
   UpdateGalleryState();
   if(CurrentPage!=null) HighlightNavigation();
  }
  if(favoritesPage!=null&&(changed||previous==null||!previous.Favorites.SequenceEqual(state.Favorites))){
   var favorites=state.Favorites.ToHashSet();
   Fill(favoritesPage,CatalogRows.Where(r=>favorites.Contains(r.Track.Id)));
  }
  if(historyPage!=null&&(changed||previous==null||!previous.History.SequenceEqual(state.History)))
  {
   var tracks=CatalogRows.ToDictionary(row=>row.Track.Id);
   Fill(historyPage,state.History.Where(tracks.ContainsKey).Select(id=>tracks[id]));
  }
  if(home!=null && CurrentPage==home && (changed || previous==null || previous.CurrentId!=state.CurrentId ||
     previous.Playing!=state.Playing || !previous.History.SequenceEqual(state.History) || !previous.Favorites.SequenceEqual(state.Favorites)))
   RenderHome(CatalogRows);
  previous=state;
 }
 bool Filter(TrackRow r)=>r.Name.Contains(SearchTerm,StringComparison.OrdinalIgnoreCase)||r.Singer.Contains(SearchTerm,StringComparison.OrdinalIgnoreCase);
 public TrackRow[] Members()=>Local?LocalMembers(SelectedPlaylistId):ProviderMembers(SelectedPlaylistId);
 public void SetPage(int number)
 {
  var rows=Members();
  PageNumber=Math.Clamp(number,0,Math.Max(0,(rows.Length-1)/50));
  if(Program.Desktop)
  {
   prevPage.IsVisible=nextPage.IsVisible=false;
   Fill(DetailPage,filterPage==DetailPage?rows.Where(MatchesFilter):rows);
  }
  else
  {
   Fill(DetailPage,rows.Skip(PageNumber*50).Take(50));
   prevPage.IsVisible=nextPage.IsVisible=rows.Length>50;
  }
 }
 internal void ShowLocalPlaylists()=>Navigate(galleryPage);
 public void OpenPlaylist(long id)
 {
  if(!Local)
  {
   var lists=displayedSnapshot?.Playlists;
   if(lists==null||id<1||id>lists.Count)return;
  }
  if(CurrentPage!=null && (CurrentPage!=DetailPage || SelectedPlaylistId!=id)){back.Push(Here());forward.Clear();}
  PresentPlaylist(id,"");
 }
 private void PresentPlaylist(long id,string filter)
 {
  Save();
  if(!Local&&displayedSnapshot is { } current && id>=1&&id<=current.Playlists.Count)
   providerPlaylistId=current.Playlists[(int)id-1].ProviderPlaylistId;
  SelectedPlaylistId=id;
  FilterText=filter;
  filterPage=DetailPage;
  SetPage(0);
  var title=Local?Host.Player.State.Lists.FirstOrDefault(list=>list.Id==id)?.Name:
   displayedSnapshot?.Playlists[(int)id-1].Name;
  UpdateHero(title??"歌单",Members().Length);
  Navigate(DetailPage,false,saveCurrent:false);
 }
 private bool MatchesFilter(TrackRow row)=>
  row.Name.Contains(FilterText,StringComparison.OrdinalIgnoreCase)||
  row.Singer.Contains(FilterText,StringComparison.OrdinalIgnoreCase)||
  row.AlbumName.Contains(FilterText,StringComparison.OrdinalIgnoreCase);
 public void ApplyFilter(string value)
 {
  FilterText=value.Trim();
  if(home!=null && CurrentPage==home && FilterText.Length>0)Navigate(CatalogPage);
  if(CurrentPage==DetailPage){filterPage=DetailPage;SetPage(0);return;}
  if(CurrentPage==CatalogPage||CurrentPage==SearchPage)
  {
   filterPage=CurrentPage;
   Fill(CurrentPage,CatalogRows.Where(MatchesFilter));
  }
 }
 public void RefreshFavoriteRows(string? key=null)
 {
  foreach(var list in Lists.Values)
   foreach(var row in list.Items.OfType<TrackRow>())
    if(key==null||string.Equals(row.Track.Key,key,StringComparison.OrdinalIgnoreCase))row.RefreshFavorite();
 }
 internal void CollectPlaybackChanges(string? previousKey,string? currentKey,HashSet<TrackRow> changed)
 {
  foreach(var list in Lists.Values)
   InteractionController.Find(list)?.CollectPlaybackChanges(previousKey,currentKey,changed);
 }

 public void RefreshPlayingRows()
 {
  foreach(var list in Lists.Values)
   foreach(var row in list.Items.OfType<TrackRow>())row.Refresh();
  foreach(var list in Lists.Values)
   InteractionController.Find(list)?.RefreshCurrentState();
 }
 public async Task SearchAsync(){
  if(Local){Fill(SearchPage,CatalogRows.Where(Filter));Navigate(SearchPage);return;}
  if(string.IsNullOrWhiteSpace(SearchTerm))return;
  await Host.Concept.SearchAsync(SearchTerm,page=>{
   Fill(SearchPage,page.Tracks.Select(t=>new TrackRow(new CoreTrack(-1,"kugou-concept:"+Host.Concept.AccountKey+":"+t.Id,t.Title,t.Artist,t.Album,t.Seconds,t.Cover),this)));
   Navigate(SearchPage);
  });
 }
 private void ContinueLoadedList(List<TrackRow> visible,TrackRow[] page)
 {
  if(!Program.Desktop||visible.Count==0||page.Length==0||!Host.Player.IsPlayingAudio)return;
  var prior=visible.Where(r=>r.CanUsePlatform).ToArray();
  var next=page.Where(r=>r.CanUsePlatform).ToArray();
  if(next.Length==0||!Host.Adapter.CanContinueList(prior))return;
  Host.Player.Submit("extend-page",()=>Host.Adapter.ContinueListAsync(prior,next,Host.Concept));
 }

 internal Task SaveLocalViewAsync()
 {
  if(!Local||Host.Workspace!=this)return Task.CompletedTask;
  long? id=CurrentPage==DetailPage?SelectedPlaylistId:CurrentPage==CatalogPage?0L:null;
  double offset=id!=null && Lists.TryGetValue(CurrentPage,out var list)
      ?InteractionController.For(list).CaptureView().Offset.Y:0;
  return DesktopPreferences.SetBehaviorAsync(p=>p with{LastLocalList=id,LastListOffset=offset});
 }

 internal void RestoreLocalView()
 {
  if(!Local||Host.Workspace!=this||back.Count>0||forward.Count>0||SearchTerm.Length>0)return;
  var options=DesktopPreferences.Behavior;
  if(!options.RestoreQueue||options.LastLocalList is not long id)return;
  if(id==0)Navigate(CatalogPage);
  else if(Host.Player.State.Lists.Any(l=>l.Id==id))OpenPlaylist(id);
  else return;
  if(Lists.TryGetValue(CurrentPage,out var list))
   InteractionController.For(list).RestoreSongView(new(new(0,Math.Max(0,options.LastListOffset)),[]));
 }

 private SongViewKey? CurrentSongView()
 {
  if(CurrentPage==null)return null;
  if(CurrentPage==onlinePage)return onlineListKey;
  if(!Lists.ContainsKey(CurrentPage))return null;
  if(CurrentPage!=DetailPage&&!IsNeteaseCollectionPage(CurrentPage)&&!(IsQq&&IsQqDetail(CurrentPage)))return new(CurrentPage,null);
  if(SelectedPlaylistId==0)return null;
  return new(CurrentPage,IsKugou?providerPlaylistId:SelectedPlaylistId.ToString(System.Globalization.CultureInfo.InvariantCulture));
 }
 public void Save()
 {
  if(CurrentSongView() is not { } key)return;
  var controller=InteractionController.For(Lists[key.Page]);
  positions[key]=controller.CaptureView();
  controller.SuspendFollow();
 }
 public void Restore()
 {
  if(CurrentSongView() is not { } key)return;
  var controller=InteractionController.For(Lists[key.Page]);
  if(positions.TryGetValue(key,out var state))controller.RestoreSongView(state);
  else
  {
   controller.RestoreView(new(default,[]));
   controller.FollowCurrent(firstOpen:true);
  }
 }
 internal void FollowPlayback()
 {
  if(CurrentSongView() is { } key)
   InteractionController.For(Lists[key.Page]).FollowCurrent();
 }
 public void Navigate(R2Page page,bool push=true,bool saveCurrent=true)
 {
  if(saveCurrent)Save();
  if(push&&CurrentPage!=null&&CurrentPage!=page){back.Push(Here());forward.Clear();}
  if(IsNetease && CurrentPage!=page)
  {
   CancelNeteaseCatalog();
   if(CurrentPage==DetailPage) neteaseNextPage=null;
   if(CurrentPage==neteaseAccount&&neteaseQr.Content!=null)CancelNeteaseAccount();
  }
  if(IsQq && CurrentPage!=page)PauseQq();
  CurrentPage=page;
  if(page==home && previous!=null) RenderHome(CatalogRows);
  heading.Text=page.DisplayName;
  if (libraryTools != null) libraryTools.IsVisible = page == CatalogPage;
  heading.IsVisible=IsNetease||IsQq||page!=DetailPage&&page!=onlinePage;
  var motion=DesignTokens.ShaderDegrade ? 0 : DesktopPreferences.Behavior.MotionLevel;
  content.Transitions=null;
  content.Content=page.View;
  if(motion>0)
  {
   content.Opacity=.72;
   content.RenderTransform=TransformOperations.Parse(motion==1?"translateY(5px)":"translateY(10px)");
   content.Transitions=new()
   {
    new DoubleTransition { Property=Visual.OpacityProperty,Duration=DesignTokens.MotionEffectsDefault.Duration,Easing=DesignTokens.EmphasizedDecelerate },
    new TransformOperationsTransition { Property=Visual.RenderTransformProperty,Duration=DesignTokens.MotionSpatialFast.Duration,Easing=DesignTokens.EmphasizedDecelerate }
   };
  }
  content.Opacity=1;
  content.RenderTransform=TransformOperations.Parse("translateY(0px)");
  status.IsVisible=IsKugou&&page!=DetailPage&&page!=onlinePage&&page.DisplayName!="我的账号";
  status.Text=IsKugou?Host.Concept.Summary:"";
  HighlightNavigation();
  Restore();
  if(IsNetease && ReferenceEquals(Host.Workspace,this))EnterNeteasePage(page);
  if(IsQq && ReferenceEquals(Host.Workspace,this))EnterQqPage(page);
 }
 private void HighlightNavigation()
 {
  foreach(var (button,page) in navPages)button.Classes.Set("selected",button.IsVisible&&page==CurrentPage);
  foreach(var (button,id) in navPlaylists)button.Classes.Set("selected",button.IsVisible&&CurrentPage==DetailPage&&id==SelectedPlaylistId);
  foreach(var (button,title) in discoveryNavigation)
   button.Classes.Set("selected",button.IsVisible&&CurrentPage==onlinePage&&onlineHeading?.Text==title);
  IsWorkspaceFallbackSelected=!navPages.Keys.Concat(navPlaylists.Keys).Concat(discoveryNavigation.Keys)
      .Any(button=>button.IsVisible&&button.Classes.Contains("selected"));
  OnPropertyChanged(nameof(IsLocalFallbackSelected));OnPropertyChanged(nameof(IsKugouFallbackSelected));OnPropertyChanged(nameof(IsNeteaseFallbackSelected));OnPropertyChanged(nameof(IsQqFallbackSelected));
 }
 private BrowsePoint Here()=>new(CurrentPage,SelectedPlaylistId,FilterText,IsQqArtistAlbum(CurrentPage)?qqArtistAlbumMid:null);
 private void RestorePoint(BrowsePoint point)
 {
  if(IsNetease){RestoreNeteasePage(point.Page,point.Playlist,point.Filter);return;}
  if(IsQq){RestoreQqPoint(point);return;}
  if(point.Page==DetailPage){PresentPlaylist(point.Playlist,point.Filter);return;}
  Navigate(point.Page,false);
  ApplyFilter(point.Filter);
 }
 public void Back(){if(back.TryPop(out var point)){forward.Push(Here());RestorePoint(point);}}
 public void Forward(){if(forward.TryPop(out var point)){back.Push(Here());RestorePoint(point);}}
 public void ShowLyrics(){if(lyricsPage!=null)Navigate(lyricsPage);}
 public void ShowPlugins()
 {
  pluginPage??=new R2Page("DLC 插件中心",new PluginManager(Host));
  Navigate(pluginPage);
 }

}
public sealed partial class ShellModel:ObservableObject,IDisposable {
 internal P2AWorkspace Concept {get;}
 public CorePresentation Player {get;}public WorkspaceState LocalWorkspace {get;}
 private WorkspaceState? kugouWorkspace, neteaseWorkspace, qqWorkspace;
 public WorkspaceState KugouConceptWorkspace => kugouWorkspace ??= CreateOnlineWorkspace(WorkspaceKind.Kugou);
 public WorkspaceState NeteaseWorkspace => neteaseWorkspace ??= CreateOnlineWorkspace(WorkspaceKind.Netease);
 public WorkspaceState QqWorkspace => qqWorkspace ??= CreateOnlineWorkspace(WorkspaceKind.Qq);
 private WorkspaceState CreateOnlineWorkspace(WorkspaceKind kind)
 {
  var started=Program.StartupElapsedMs;
  var result=new WorkspaceState(this,kind);
  Program.StartupSpan(kind switch
  {
   WorkspaceKind.Netease=>"netease_workspace_first_build",
   WorkspaceKind.Qq=>"qq_workspace_first_build",
   _=>"kugou_workspace_first_build"
  },started);
  return result;
 }
 WorkspaceState workspace=null!;public WorkspaceState Workspace=>workspace;public Control WorkspaceRoot=>workspace.Root;
 private string? lastPlaylistTitle;
 public string PlaybackSourceTip=>string.IsNullOrWhiteSpace(lastPlaylistTitle)?SourceLabel:SourceLabel+" · "+lastPlaylistTitle;
 public string SourceLabel{
  get{
   if(Player.State.CurrentId==0)return "当前没有播放歌曲";
   var track=Player.State.Tracks.FirstOrDefault(t=>t.Id==Player.State.CurrentId);
   if(track?.Key.StartsWith(CorePlaybackAdapter.QqPrefix,StringComparison.Ordinal)==true)
    return "歌曲来源：QQ 音乐";
   if(track?.Key.StartsWith(CorePlaybackAdapter.NeteasePrefix,StringComparison.Ordinal)==true)
    return "歌曲来源：网易云音乐";
   if(track?.Key.StartsWith(CorePlaybackAdapter.QqPrefix,StringComparison.Ordinal)==true)
    return "歌曲来源：QQ 音乐";
   if(track?.Key.StartsWith("kugou-concept:",StringComparison.Ordinal)==true)
    return P2AWorkspace.M210ConsentQueueUi?"歌曲来源：酷狗概念版（合成验收）":"歌曲来源：酷狗概念版";
   return "歌曲来源：本地音乐";
  }
 }
 public bool ToolbarAccountVisible => Workspace.IsNetease || Workspace.IsQq || KugouEnabled;
 public string AccountLabel => Workspace.IsNetease ? Workspace.NeteaseAccountLabel
  : Workspace.IsQq ? Workspace.QqAccountLabel
  : Concept.Connected ? Concept.Profile?.Name ?? "酷狗已登录" : "登录酷狗";
 public Control AccountAvatar => Workspace.IsNetease ? Workspace.NeteaseAccountArtwork(24)
  : Workspace.IsQq ? Workspace.QqAccountArtwork(24)
  : Concept.Cover(Concept.AccountKey,Concept.Profile?.Avatar,24);
 private Guid lastEntry;
 private string? lastCatalogIdentity;
 private bool lastPlaying;
 public void ShowAccount()
 {
  if(!KugouEnabled)return;
  Switch(KugouConceptWorkspace);
  KugouConceptWorkspace.Navigate(KugouConceptWorkspace.Pages.Single(page=>page.DisplayName=="我的账号"));
 }
 public ICommand SwitchLocalCommand {get;}public ICommand SwitchKugouCommand {get;}public ICommand SwitchNeteaseCommand {get;}public ICommand SwitchQqCommand {get;}
 internal ShellModel(CorePlaybackAdapter core){Adapter=core;Concept=new P2AWorkspace(core);Player=new CorePresentation(core);LocalWorkspace=new(this,true);SwitchNeteaseCommand=new RelayCommand(()=>Switch(NeteaseWorkspace));SwitchQqCommand=new RelayCommand(()=>Switch(QqWorkspace));SwitchLocalCommand=new RelayCommand(()=>Switch(LocalWorkspace));SwitchKugouCommand=new RelayCommand(()=>{if(KugouEnabled)Switch(KugouConceptWorkspace);});Concept.Changed+=AccountChanged;Player.Updated+=OnSnapshot;Adapter.DesktopUnavailableChanged+=RefreshUnavailable;Adapter.NeteaseNotice+=Player.Notify;Adapter.QqNotice+=Player.Notify;Switch(LocalWorkspace);Player.Attach(this);}
 internal void AccountChanged(){OnPropertyChanged(nameof(ToolbarAccountVisible));OnPropertyChanged(nameof(AccountLabel));OnPropertyChanged(nameof(AccountAvatar));}
 internal void RefreshBuiltKugouRows() => kugouWorkspace?.RefreshPlayingRows();
 internal bool IsNeteaseFavorite(long id) => neteaseWorkspace?.IsNeteaseFavorite(id) == true;
 internal void RefreshNeteaseFavorites()
 {
     neteaseWorkspace?.RefreshFavoriteRows();
     foreach (var row in Player.DisplayPlaybackQueue)
         if (row.IsNeteaseTrack) row.RefreshFavorite();
     if (Player.DisplayedPlayingSong is { IsNeteaseTrack: true } current) current.RefreshFavorite();
 }
 internal Task FinishNeteaseLikesAsync() => neteaseWorkspace?.FinishNeteaseLikesAsync() ?? Task.CompletedTask;
 internal Task FinishQqLikesAsync() => qqWorkspace?.FinishQqLikesAsync() ?? Task.CompletedTask;
 internal void RefreshBuiltKugouFavorites(string key) => kugouWorkspace?.RefreshFavoriteRows(key);
 void RefreshUnavailable(string reason){ LocalWorkspace.RefreshPlayingRows();kugouWorkspace?.RefreshPlayingRows();neteaseWorkspace?.RefreshPlayingRows();qqWorkspace?.RefreshPlayingRows();foreach(var row in Player.DisplayPlaybackQueue)row.Refresh();if(reason.Length>0)Player.NotifyUnavailable(reason); }
 void OnSnapshot()
 {
  LocalWorkspace.Refresh();kugouWorkspace?.Refresh();qqWorkspace?.Refresh();
  var current=Player.DisplayedPlayingSong?.CatalogIdentity;
  var previous=lastCatalogIdentity;
  var entryChanged=lastEntry!=Player.State.CurrentEntryId;
  var title=Adapter.AudiblePlaylistTitle;
  if(!entryChanged&&previous==current&&lastPlaying==Player.State.Playing&&lastPlaylistTitle==title)return;
  lastPlaylistTitle=title;
  OnPropertyChanged(nameof(PlaybackSourceTip));
  lastEntry=Player.State.CurrentEntryId;lastPlaying=Player.State.Playing;
  lastCatalogIdentity=current;
  // Catalog, search and favorites can share the same TrackRow.
  var changed=new HashSet<TrackRow>();
  LocalWorkspace.CollectPlaybackChanges(previous,current,changed);
  kugouWorkspace?.CollectPlaybackChanges(previous,current,changed);
  neteaseWorkspace?.CollectPlaybackChanges(previous,current,changed);
  qqWorkspace?.CollectPlaybackChanges(previous,current,changed);
  foreach(var row in changed)row.RefreshPlayback(previous!=current || (entryChanged&&row.Origin!=null));
  if(entryChanged)workspace?.FollowPlayback();
  OnPropertyChanged(nameof(SourceLabel));
 }
 public void Switch(WorkspaceState next){if(next.IsKugou&&!KugouEnabled)return;if(ReferenceEquals(workspace,next))return;workspace?.Save();workspace?.PauseOnlineWork();workspace=next;OnPropertyChanged(nameof(Workspace));OnPropertyChanged(nameof(WorkspaceRoot));AccountChanged();next.Restore();if(next.IsNetease)next.ResumeNetease();if(next.IsQq)next.ResumeQq();}
 public void Dispose(){qqWorkspace?.PauseOnlineWork();qqWorkspace?.DisposeQq();neteaseWorkspace?.DisposeNetease();Concept.Changed-=AccountChanged;Player.Updated-=OnSnapshot;Adapter.DesktopUnavailableChanged-=RefreshUnavailable;Adapter.NeteaseNotice-=Player.Notify;Adapter.QqNotice-=Player.Notify;Player.Dispose();Concept.Dispose();PreviewAssets.Dispose();}
}
