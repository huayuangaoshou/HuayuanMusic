using Avalonia;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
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
        static TextBlock Caption(string text, double size = 13)
        {
            var label = Label(text, size);
            label.Classes.Add("muted");
            return label;
        }
        static Button ActionButton(string text, Action run) => new()
        {
            Content = text, Classes = { "glass-pill" }, Command = new RelayCommand(run)
        };

        var heroGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,2*"), ColumnSpacing = 18 };
        var intro = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var hour = DateTime.Now.Hour;
        var greeting = hour < 6 ? "夜深了" : hour < 12 ? "早上好" : hour < 18 ? "下午好" : "晚上好";
        var eyebrow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
        eyebrow.Children.Add(new Border { Classes = { "panel-accent" } });
        eyebrow.Children.Add(Caption($"{greeting}   ·   {rows.Length:N0} 首本地音乐", 14));
        intro.Children.Add(eyebrow);
        var title = Label("", 30, true);
        var credit = Caption("", 15);
        intro.Children.Add(title);
        intro.Children.Add(credit);
        var actions = new WrapPanel { ItemSpacing = 9, LineSpacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        var primary = new Button { Classes = { "primary" }, Padding = new Thickness(20, 9) };
        actions.Children.Add(primary);
        if (featured != null) actions.Children.Add(ActionButton("浏览曲库", () => Navigate(CatalogPage)));
        intro.Children.Add(actions);
        heroGrid.Children.Add(intro);

        Control art;
        if (featured == null)
        {
            title.Text = "从第一首歌开始";
            credit.Text = "选择音乐文件夹，将歌曲加入本地曲库";
            primary.Content = "添加音乐文件夹";
            primary.Click += (_, _) => OpenFolderManager();
            art = new Border { Width = 200, Height = 200, CornerRadius = new(19), ClipToBounds = true,
                Child = new SkySleeve("Huayuan", "Music") };
        }
        else
        {
            var sleeve = new TrackArtwork { DisplaySize = 200, ArtworkRadius = 19 };
            art = sleeve;
            var index = 0;
            var count = Caption("");
            void Move(int step)
            {
                index = (index + step + picks.Count) % picks.Count;
                var pick = picks[index];
                title.Text = pick.Name;
                credit.Text = string.Join("  ·  ", new[] { pick.Singer, pick.AlbumName }.Where(s => !string.IsNullOrWhiteSpace(s)));
                ToolTip.SetTip(title, title.Text);
                ToolTip.SetTip(credit, credit.Text);
                count.Text = $"{index + 1} / {picks.Count}";
                sleeve.DataContext = pick;
                primary.Content = pick == now ? snapshot.Playing ? "暂停" : "继续播放" : "播放这首";
                primary.Command = pick == now ? Host.Player.TogglePlayPauseCommand : pick.PlayCommand;
            }
            Move(0);
            if (picks.Count > 1)
            {
                Button Arrow(string text, string resource, int step)
                {
                    var icon = new PathIcon { Width = 12, Height = 12 };
                    icon.Bind(PathIcon.DataProperty, icon.GetResourceObservable(resource));
                    var button = new Button { Classes = { "glass-pill" }, Width = 32, Height = 32,
                        Content = icon, Padding = new Thickness(0), Command = new RelayCommand(() => Move(step)) };
                    AutomationProperties.SetName(button, text);
                    ToolTip.SetTip(button, text);
                    return button;
                }
                intro.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
                    Children = { Arrow("上一个", "GlassBack", -1), count, Arrow("下一个", "GlassForward", 1) } });
            }
        }
        var jacket = new Border { Classes = { "home-jacket" }, Width = 200, Height = 200,
            HorizontalAlignment = HorizontalAlignment.Left, Child = art };
        var artwork = new Viewbox { Stretch = Stretch.Uniform, MaxHeight = 288, MaxWidth = 406,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new Grid { Width = 282, Height = 200, Children = { new HomeRecord(), jacket } } };
        Grid.SetColumn(artwork, 1);
        heroGrid.Children.Add(artwork);
        heroGrid.SizeChanged += (_, _) => title.FontSize = Math.Clamp(Math.Round(heroGrid.Bounds.Width / 26), 26, 42);
        var sky = new Border { CornerRadius = new(18), Opacity = .34, IsHitTestVisible = false };
        sky.Bind(Border.BackgroundProperty, sky.GetResourceObservable("SourceLight"));
        var banner = new Border { Classes = { "collection" }, Padding = new Thickness(24, 18),
            Margin = new Thickness(0), Child = heroGrid };
        TintCollection(banner, art);
        highlights.Children.Add(new Grid { Children = { sky, banner } });

        if (rows.Length > 0)
        {
            var quick = new UniformGrid { Columns = 3 };
            void Link(string name, R2Page target, string geometry)
            {
                var icon = new PathIcon { Data = Geometry.Parse(geometry), Width = 16, Height = 16 };
                icon.Bind(PathIcon.ForegroundProperty, icon.GetResourceObservable("R2RedInk"));
                var button = new Button { Classes = { "home-link" }, Command = new RelayCommand(() => Navigate(target)),
                    Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10,
                        Children = { icon, Label(name, 14, true) } } };
                AutomationProperties.SetName(button, name);
                quick.Children.Add(button);
            }
            Link("我的收藏", favoritesPage!, "M12 21L3 12C-3 4 7 -1 12 6C17 -1 27 4 21 12Z");
            Link("我的歌单", galleryPage, "M2 3H20V6H2Z M2 10H14V13H2Z M2 17H11V20H2Z M16 11L23 16L16 21Z");
            Link("播放历史", historyPage!, "M12 1A11 11 0 1 0 12 23A11 11 0 1 0 12 1Z M12 4A8 8 0 1 1 12 20A8 8 0 1 1 12 4Z M11 6H13V12L17 15L16 17L11 13Z");
            highlights.Children.Add(quick);
        }

        void Section(string name, R2Page page, IEnumerable<Button> cards, bool compact = false)
        {
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            header.Children.Add(Label(name, 19, true));
            var all = ActionButton("查看全部", () => Navigate(page));
            AutomationProperties.SetName(all, "查看全部" + name);
            Grid.SetColumn(all, 1);
            header.Children.Add(all);
            var tiles = new UniformGrid { Columns = 1, Margin = new Thickness(-5, 0) };
            foreach (var card in cards) tiles.Children.Add(card);
            tiles.SizeChanged += (_, _) =>
            {
                var width = tiles.Bounds.Width;
                if (compact)
                {
                    tiles.Columns = width >= 1680 ? 6 : width >= 830 ? 3 : width >= 510 ? 2 : 1;
                    return;
                }
                // Balance partial rows without stretching a single cover across the shelf.
                var capacity = Math.Clamp((int)(width / 138), 1, 8);
                var rowCount = Math.Max(1, (int)Math.Ceiling(tiles.Children.Count / (double)capacity));
                var balanced = (int)Math.Ceiling(tiles.Children.Count / (double)rowCount);
                tiles.Columns = Math.Clamp(Math.Max(balanced, (int)Math.Ceiling(width / 246)), 1, capacity);
            };
            highlights.Children.Add(new StackPanel { Spacing = 6, Children = { header, tiles } });
        }
        static Button Tile(string name, string detail, Control cover, System.Windows.Input.ICommand command)
        {
            var frame = new Viewbox { Stretch = Stretch.Uniform, Child = cover };
            var tile = new Button { Classes = { "home-tile" }, Command = command, MaxWidth = 236,
                Content = new StackPanel { Spacing = 5, Children = { frame, Label(name, 15, true), Caption(detail) } } };
            AutomationProperties.SetName(tile, name);
            ToolTip.SetTip(tile, name);
            return tile;
        }
        static Button Song(TrackRow row)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("48,*,Auto"), ColumnSpacing = 10 };
            grid.Children.Add(new TrackArtwork { DataContext = row, DisplaySize = 48, ArtworkRadius = 10 });
            var info = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center,
                Children = { Label(row.Name, 14, true), Caption(row.Singer) } };
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);
            var duration = Caption(row.Duration, 12);
            Grid.SetColumn(duration, 2);
            grid.Children.Add(duration);
            var song = new Button { Classes = { "home-tile" }, Command = row.PlayCommand, Content = grid };
            AutomationProperties.SetName(song, row.PlayLabel);
            ToolTip.SetTip(song, row.Name);
            return song;
        }
        if (recent.Length > 0) Section("最近播放", historyPage!, recent.Select(Song), true);
        else if (rows.Length > 1) Section("来自曲库", CatalogPage, rows.Where(r => r != featured).Take(6).Select(Song), true);
        if (snapshot.Lists.Length > 0)
        {
            Section("我的歌单", galleryPage, snapshot.Lists.Take(8).Select(list =>
            {
                var first = list.SongIds.Select(id => byId.GetValueOrDefault(id)).FirstOrDefault(r => r?.Track.Cover != null);
                Control cover = first == null
                    ? new Border { Width = 180, Height = 180, CornerRadius = new(12), ClipToBounds = true,
                        Child = new SkySleeve(list.Name, "Playlist") }
                    : new TrackArtwork { DisplaySize = 180, ArtworkRadius = 12, DataContext = first };
                return Tile(list.Name, $"{list.SongIds.Length} 首", cover, new RelayCommand(() => OpenPlaylist(list.Id)));
            }));
        }
        if (liked.Length > 0) Section("我的收藏", favoritesPage!, liked.Select(row =>
            Tile(row.Name, row.Singer, new TrackArtwork { DisplaySize = 180, ArtworkRadius = 12, DataContext = row }, row.PlayCommand)));
        var artists = recent.Where(x => !string.IsNullOrWhiteSpace(x.Singer)).DistinctBy(x => x.Singer).ToArray();
        if (artists.Length > 0)
        {
            highlights.Children.Add(Label("最近听过的歌手", 19, true));
            var links = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            foreach (var artist in artists)
            {
                var link = ActionButton(artist.Singer, () => { Navigate(CatalogPage); ApplyFilter(artist.Singer); });
                link.Content = Label(artist.Singer, 13);
                link.MaxWidth = 260;
                ToolTip.SetTip(link, artist.Singer);
                links.Children.Add(link);
            }
            highlights.Children.Add(links);
        }
    }
}

// The record is decorative. Only the jacket hosts a live artwork control.
internal sealed class HomeRecord : Control
{
    private static readonly LinearGradientBrush Vinyl = new()
    {
        StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
        GradientStops = new() { new(DesignTokens.DarkBase, 0), new(DesignTokens.RailHover, .38),
            new(DesignTokens.DarkBase, .64), new(DesignTokens.RailBase, 1) }
    };
    private static readonly Pen Groove = new(new SolidColorBrush(DesignTokens.RailInk, .13), .7);
    private static readonly IBrush Label = new SolidColorBrush(DesignTokens.MistViolet);

    public HomeRecord() => IsHitTestVisible = false;

    public override void Render(DrawingContext context)
    {
        var center = new Point(188, 100);
        context.DrawEllipse(Vinyl, Groove, center, 93, 93);
        for (var radius = 36; radius < 92; radius += 4)
            context.DrawEllipse(null, Groove, center, radius, radius);
        context.DrawEllipse(Label, Groove, center, 31, 31);
    }
}
