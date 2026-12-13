using Avalonia;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;

namespace HuayuanPreview.R2;

public sealed partial class WorkspaceState
{
    private R2Page? home;
    private TrackRow[]? homeSource;
    private Dictionary<int,TrackRow> homeLookup = new();
    private readonly StackPanel highlights = new() { Spacing = 16, Margin = new Thickness(2,0,8,12) };

    private void RenderHome(TrackRow[] rows)
    {
        if (home == null || CurrentPage != home) return;
        var snapshot = Host.Player.State;
        if (!ReferenceEquals(rows, homeSource))
        {
            homeLookup = rows.ToDictionary(t => t.Track.Id);
            homeSource = rows;
        }
        var byId = homeLookup;
        var recent = snapshot.History.Where(byId.ContainsKey).Distinct().Select(id => byId[id]).Take(6).ToArray();
        var liked = snapshot.Favorites.Reverse().Where(byId.ContainsKey).Select(id => byId[id]).Take(8).ToArray();
        var now = byId.GetValueOrDefault(snapshot.CurrentId);
        var picks = recent.Concat(liked).Concat(rows).DistinctBy(r => r.Track.Id).Take(12).ToList();
        if (now != null) { picks.Remove(now); picks.Insert(0,now); }
        var featured = picks.FirstOrDefault();
        highlights.Children.Clear();

        static TextBlock Label(string text, double size, bool bold = false) => new()
        {
            Text = text, FontSize = size, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };
        static Button ActionButton(string text, Action run) => new()
        {
            Content = text, Classes = { "glass-pill" }, Command = new RelayCommand(run)
        };
        var heroGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(12,8), ColumnSpacing = 20 };
        var intro = new StackPanel { Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
        var hour = DateTime.Now.Hour;
        intro.Children.Add(Label((hour < 6 ? "夜深了" : hour < 12 ? "早上好" : hour < 18 ? "下午好" : "晚上好") + $"   ·   {rows.Length} 首本地音乐", 14));
        var title = Label(featured?.Name ?? "从第一首歌开始", 30, true);
        var credit = Label(featured?.Singer ?? "选择音乐文件夹，将歌曲加入本地曲库", 15);
        intro.Children.Add(title);
        intro.Children.Add(credit);
        var actions = new WrapPanel { ItemSpacing = 10, LineSpacing = 4 };
        var primary = new Button { Classes = { "primary" }, Padding = new Thickness(20,9) };
        if (featured == null) { primary.Content = "添加音乐文件夹"; primary.Click += (_,_) => OpenFolderManager(); }
        else if (now != null) { primary.Content = snapshot.Playing ? "暂停" : "继续播放"; primary.Command = Host.Player.TogglePlayPauseCommand; }
        else { primary.Content = "播放这首"; primary.Command = featured.PlayCommand; }
        actions.Children.Add(primary);
        actions.Children.Add(ActionButton("浏览曲库", () => Navigate(CatalogPage)));
        intro.Children.Add(actions);
        heroGrid.Children.Add(intro);
        Control art = featured == null ? new Border { Width=184, Height=184, CornerRadius=new(18), ClipToBounds=true, Child=new SkySleeve("Huayuan","Music") }
            : new TrackArtwork { DisplaySize=184, ArtworkRadius=18, DataContext=featured };
        if (picks.Count > 1 && art is TrackArtwork sleeve)
        {
            int index = 0;
            var count = Label($"1 / {picks.Count}", 13);
            void Move(int step)
            {
                index = (index + step + picks.Count) % picks.Count;
                var pick = picks[index];
                title.Text = pick.Name;
                credit.Text = pick.Singer;
                count.Text = $"{index+1} / {picks.Count}";
                sleeve.DataContext = pick;
                primary.Content = pick == now ? snapshot.Playing ? "暂停" : "继续播放" : "播放这首";
                primary.Command = pick == now ? Host.Player.TogglePlayPauseCommand : pick.PlayCommand;
            }
            var rail = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            rail.Children.Add(ActionButton("上一个", () => Move(-1)));
            rail.Children.Add(count);
            rail.Children.Add(ActionButton("下一个", () => Move(1)));
            intro.Children.Add(rail);
        }
        Grid.SetColumn(art,1);
        heroGrid.Children.Add(art);
        var sky = new Border { CornerRadius=new(18), ClipToBounds=true, Opacity=.24, IsHitTestVisible=false,
            Background=new LinearGradientBrush { StartPoint=RelativePoint.TopLeft,EndPoint=RelativePoint.BottomRight,
                GradientStops=new(){new(DesignTokens.Petal,0),new(DesignTokens.BlueMid,1)} } };
        var banner = new Border { Classes={ "collection" }, Margin=new Thickness(0), Child=heroGrid };
        TintCollection(banner, art);
        highlights.Children.Add(new Grid { Children={ sky,banner } });

        void Section(string name, R2Page page, IEnumerable<Control> cards)
        {
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            header.Children.Add(Label(name,19,true));
            var all = ActionButton("查看全部", () => Navigate(page));
            Grid.SetColumn(all,1); header.Children.Add(all);
            highlights.Children.Add(header);
            var strip = new StackPanel { Orientation=Orientation.Horizontal, Spacing=16 };
            foreach(var card in cards) strip.Children.Add(card);
            highlights.Children.Add(new ScrollViewer { Content=strip,
                HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        }
        Button Song(TrackRow row) => new()
        {
            Command = row.PlayCommand, Width=142, Padding=new Thickness(6), CornerRadius=new(14),
            Content = new StackPanel { Width=128, Spacing=6, Children =
            {
                new TrackArtwork { DataContext=row, DisplaySize=128, ArtworkRadius=12 },
                Label(row.Name,14,true), Label(row.Singer,12)
            }}
        };
        if (recent.Length>0) Section("最近播放", historyPage!,recent.Select(Song));
        else if(rows.Length>1) Section("来自曲库",CatalogPage,rows.Skip(1).Take(8).Select(Song));
        if(snapshot.Lists.Length>0) Section("我的歌单",galleryPage,snapshot.Lists.Take(8).Select(list => new Button
        {
            Width=142, Padding=new Thickness(6), Command=new RelayCommand(()=>OpenPlaylist(list.Id)),
            Content=new StackPanel { Width=128, Spacing=6, Children={ CoverFor(list.Id,128),Label(list.Name,14,true),Label($"{list.SongIds.Length} 首",12) } }
        }));
        if(liked.Length>0) Section("我的收藏",favoritesPage!,liked.Select(Song));
        var artists = recent.Where(x=>!string.IsNullOrWhiteSpace(x.Singer)).DistinctBy(x=>x.Singer).ToArray();
        if(artists.Length>0)
        {
            highlights.Children.Add(Label("最近听过的歌手",19,true));
            var links=new WrapPanel { ItemSpacing=8, LineSpacing=8 };
            foreach(var artist in artists) links.Children.Add(ActionButton(artist.Singer,()=>{Navigate(CatalogPage); ApplyFilter(artist.Singer);}));
            highlights.Children.Add(links);
        }
    }
}
