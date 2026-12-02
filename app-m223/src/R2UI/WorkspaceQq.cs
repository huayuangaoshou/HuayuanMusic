using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using HuayuanMusic.Provider.Qq;

namespace HuayuanPreview.R2;

// R40 A3: QQ workspace, guest search only. Reuses existing tokens/state views; no new visual language.
public sealed partial class WorkspaceState
{
    private CancellationTokenSource? qqSearch;
    private StackPanel? qqResults;
    private TextBox? qqBox;
    private StateViews? qqState;
    private SelectableTextBlock? qqStatus;
    private Button? qqMore;
    private int qqPage;
    private int qqRendered;
    private string qqQuery = "";

    private (R2Page Catalog, R2Page Detail, R2Page Search, R2Page Queue, R2Page Gallery) InitializeQq(StackPanel nav)
    {
        var box = new TextBox { PlaceholderText = "搜索歌曲、歌手", Width = 328, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, "QQ 音乐搜索关键词");
        qqBox = box;
        var search = new Button { Content = "搜索", Classes = { "glass-pill" }, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(search, "搜索 QQ 音乐");
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { box, search }
        };
        var status = new SelectableTextBlock
        {
            Classes = { "muted" },
            Margin = new Thickness(0, 8, 0, 12),
            TextWrapping = TextWrapping.Wrap,
            Text = "游客态：可搜索并播放免费曲目；带「需 VIP」标记的曲目会提示登录，登录能力属于后续批次。"
        };
        qqStatus = status;
        var results = new StackPanel { Spacing = 4 };
        qqResults = results;
        var state = new StateViews { IsVisible = false };
        qqState = state;
        var more = new Button
        {
            Content = "加载更多",
            Classes = { "nav" },
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0)
        };
        AutomationProperties.SetName(more, "加载更多搜索结果");
        qqMore = more;
        var scroller = new ScrollViewer { Content = new StackPanel { Spacing = 4, Children = { results, more } } };

        var body = new Grid();
        body.Children.Add(scroller);
        body.Children.Add(state);
        var page = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        page.Children.Add(bar);
        Grid.SetRow(status, 1);
        page.Children.Add(status);
        Grid.SetRow(body, 2);
        page.Children.Add(body);

        var searchPage = new R2Page("搜索", page);
        AddNav(nav, searchPage);
        // The workspace keeps single-page semantics; the queue/detail slots stay unreachable placeholders.
        var placeholder = new R2Page("曲目详情", new Panel());

        search.Click += (_, _) => _ = SearchQqAsync(false);
        box.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            _ = SearchQqAsync(false);
        };
        more.Click += (_, _) => _ = SearchQqAsync(true);
        return (searchPage, placeholder, searchPage, placeholder, placeholder);
    }

    private async Task SearchQqAsync(bool append)
    {
        if (qqBox is null || qqResults is null) return;
        var query = (qqBox.Text ?? "").Trim();
        if (query.Length == 0)
        {
            Host.Player.Notify("先输入要搜索的关键词");
            return;
        }
        if (!append || query != qqQuery)
        {
            qqQuery = query;
            qqPage = 0;
            qqRendered = 0;
            qqResults.Children.Clear();
        }
        qqSearch?.Cancel();
        using var request = new CancellationTokenSource();
        qqSearch = request;
        qqState!.IsVisible = true;
        qqState.Loading();
        if (qqStatus != null) qqStatus.Text = $"正在搜索“{qqQuery}”…";
        if (qqMore != null) qqMore.IsVisible = false;
        try
        {
            var tracks = await Host.Adapter.GetQq().SearchAsync(qqQuery, qqPage + 1, request.Token);
            request.Token.ThrowIfCancellationRequested();
            qqPage++;
            if (tracks.Length == 0)
            {
                if (qqRendered == 0)
                {
                    qqState.Empty("没有找到相关歌曲，换个关键词试试。", "清空关键词", () =>
                    {
                        if (qqBox is null) return;
                        qqBox.Text = "";
                        qqBox.Focus();
                    });
                    if (qqStatus != null) qqStatus.Text = "没有搜索结果";
                }
                else
                {
                    qqState.IsVisible = false;
                    if (qqStatus != null) qqStatus.Text = $"已显示 {qqRendered} 首，没有更多结果";
                }
                Program.Log("QQ_SEARCH", new { page = qqPage, count = 0, total = qqRendered });
                return;
            }
            foreach (var track in tracks) qqResults.Children.Add(QqRowView(track));
            qqRendered += tracks.Length;
            qqState.IsVisible = false;
            if (qqMore != null) qqMore.IsVisible = tracks.Length >= 30;
            if (qqStatus != null)
                qqStatus.Text = $"已显示 {qqRendered} 首 · 游客态可播 {qqResults.Children.Count(row => row.Opacity >= 1)} 首";
            Program.Log("QQ_SEARCH", new { page = qqPage, count = tracks.Length, total = qqRendered });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (request.IsCancellationRequested || !ReferenceEquals(qqSearch, request)) return;
            Program.Log("QQ_SEARCH_FAILED", new { type = error.GetType().Name, page = qqPage + 1 });
            if (qqRendered == 0)
                qqState.Empty("QQ 音乐暂时不可用，请检查网络后重试。", "重试", () => _ = SearchQqAsync(false));
            else if (qqMore != null)
                qqMore.IsVisible = true;
            qqState.IsVisible = qqRendered == 0;
            if (qqStatus != null) qqStatus.Text = "QQ 音乐暂时不可用";
        }
        finally
        {
            if (ReferenceEquals(qqSearch, request)) qqSearch = null;
        }
    }

    private Control QqRowView(QqTrack track)
    {
        var title = new TextBlock
        {
            Text = track.Title,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var meta = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(track.Album) ? track.Artist : $"{track.Artist} · {track.Album}",
            Classes = { "muted" },
            FontSize = DesignTokens.FontSm,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var text = new StackPanel { Spacing = 2, Children = { title, meta } };
        var duration = new TextBlock
        {
            Text = TimeSpan.FromSeconds(Math.Max(0, track.Seconds)).ToString(@"m\:ss"),
            Classes = { "muted" },
            VerticalAlignment = VerticalAlignment.Center
        };
        var badge = new TextBlock
        {
            Text = track.PayPlay ? "需 VIP" : "可播放",
            Classes = { "muted" },
            FontSize = DesignTokens.FontXs,
            VerticalAlignment = VerticalAlignment.Center
        };
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = 12,
            Margin = new Thickness(12, 8)
        };
        row.Children.Add(text);
        Grid.SetColumn(badge, 1);
        row.Children.Add(badge);
        Grid.SetColumn(duration, 2);
        row.Children.Add(duration);

        var button = new Button
        {
            Classes = { "nav" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = row,
            Opacity = track.PayPlay ? .55 : 1
        };
        AutomationProperties.SetName(button, $"{track.Title} {track.Artist}");
        ToolTip.SetTip(button, track.PayPlay ? "该曲目需要 QQ 音乐 VIP 或登录后播放" : "播放");
        button.Click += (_, _) => _ = PlayQqRowAsync(track);
        return button;
    }

    private async Task PlayQqRowAsync(QqTrack track)
    {
        if (track.PayPlay)
        {
            Program.Log("QQ_PLAY_FAILED", new { stage = "row", reason = "vip" });
            Host.Player.Notify("该曲目需要 QQ 音乐 VIP 或登录后播放");
            return;
        }
        Host.Player.Submit("play", () => Host.Adapter.PlayQqAsync(track));
        await Host.Player.Pending;
    }

    private void PauseQq()
    {
        if (qqSearch == null) return;
        qqSearch.Cancel();
        qqSearch = null;
        if (qqState != null) qqState.IsVisible = false;
        if (qqMore != null) qqMore.IsVisible = qqRendered > 0;
        if (qqStatus != null) qqStatus.Text = "搜索已取消，可重新搜索";
    }
}
