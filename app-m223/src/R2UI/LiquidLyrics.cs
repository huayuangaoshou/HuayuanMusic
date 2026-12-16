using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HuayuanMusic.Provider.Kugou;

namespace HuayuanPreview.R2;

public partial class R2ShellView
{
    private bool showTranslation = DesktopPreferences.Behavior.Translation;
    private bool commentsOpen;
    private string? commentTrack;
    private CancellationTokenSource? commentRequest;
    private int nextCommentPage;
    private readonly HashSet<long> shownComments = [];

    private async void ToggleTranslation(object? sender, RoutedEventArgs args) => await SetTranslationAsync(!showTranslation);

    private async Task SetTranslationAsync(bool visible)
    {
        showTranslation = visible;
        desktopLyrics?.SetShowTranslation(visible);
        TranslationToggle.Classes.Set("selected", showTranslation);
        FullLyricView.ShowTranslation = showTranslation;
        await PersistPreferenceAsync(options => options with { Translation = showTranslation });
    }

    private void InstallLyricsMenu()
    {
        TranslationToggle.Classes.Set("selected", showTranslation);
        var searchVersions = MenuItemFor("搜索其他歌词版本", SearchOtherLyricsAsync);
        var importLrc = MenuItemFor("导入本地 LRC", ImportLocalLyricsAsync);
        var menu = new ContextMenu
        {
            Items =
            {
                MenuItemFor("复制当前歌词", () => CopyTextAsync(FullLyricView, LyricText(FullLyricView.ActiveLine))),
                MenuItemFor("复制全部歌词", () => CopyTextAsync(FullLyricView,
                    string.Join(Environment.NewLine, displayedLyrics.Select(LyricText)))),
                searchVersions, importLrc
            }
        };
        menu.Opening += (_, _) =>
        {
            importLrc.IsEnabled = model?.Player.DisplayedPlayingSong != null;
            searchVersions.IsEnabled = importLrc.IsEnabled && model?.KugouEnabled == true;
        };
        LyricsPane.Background = Brushes.Transparent;
        LyricsPane.ContextMenu = menu;
    }

    private static string LyricText(AvaloniaLyrics.LyricLine? line) =>
        line == null ? "" : string.IsNullOrWhiteSpace(line.Translation) ? line.Text : line.Text + Environment.NewLine + line.Translation;

    internal static async Task CopyTextAsync(Control owner, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || TopLevel.GetTopLevel(owner)?.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(text); }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        { Program.Log("R2_CLIPBOARD_FAILED", new { type = error.GetType().Name }); }
    }

    private static MenuItem MenuItemFor(string label, Func<Task> action)
    {
        var item = new MenuItem { Header = label };
        item.Click += async (_, _) => await action();
        return item;
    }

    private void InstallDesktopLyricsMenu(Button button)
    {
        var unlock = MenuItemFor("解锁桌面歌词", () =>
        {
            desktopLyrics?.SetLocked(false);
            return Task.CompletedTask;
        });
        var reset = MenuItemFor("重置位置与字号", () =>
        {
            ResetDesktopLyricsFromHost();
            return Task.CompletedTask;
        });
        var menu = new ContextMenu { Items = { unlock, reset } };
        menu.Opening += (_, _) => unlock.IsEnabled = desktopLyrics?.Locked == true;
        if (!DesignTokens.ShaderDegrade) menu.Classes.Add("popup-enter");
        button.ContextMenu = menu;
    }

    private void ShowLyricsTab(object? sender, RoutedEventArgs args) => SelectCommentTab(false);
    private void ShowCommentsTab(object? sender, RoutedEventArgs args) => SelectCommentTab(true);
    private void SelectCommentTab(bool comments)
    {
        commentsOpen = comments;
        SyncDrift();
        LyricsTab.Classes.Set("selected", !comments);
        CommentsTab.Classes.Set("selected", comments);
        LyricsPane.IsVisible = !comments;
        FullLyricView.IsActive = !comments && lyricOpen;
        CommentsPane.IsVisible = comments;
        if (!comments) return;
        CommentsPane.Transitions ??= [new DoubleTransition { Property = OpacityProperty, Duration=DesignTokens.MotionEffectsDefault.Duration,Easing=DesignTokens.MotionEffectsDefault.Curve }];
        CommentsPane.Opacity = 0;
        Dispatcher.UIThread.Post(() => { if (commentsOpen) CommentsPane.Opacity = 1; });
        if (nextCommentPage == 1 && commentRequest == null) _ = FetchCommentsAsync();
    }

    private void UpdateCommentTrack(TrackRow? row)
    {
        if (row?.CanUseComments != true && commentsOpen) SelectCommentTab(false);
        var key = row?.CanUseComments == true ? row.CatalogIdentity : null;
        if (commentTrack == key && nextCommentPage != 0) return;
        commentRequest?.Cancel();
        commentRequest = null;
        commentTrack = key;
        nextCommentPage = 1;
        shownComments.Clear();
        HotComments.Children.Clear();
        LatestComments.Children.Clear();
        CommentBadge.IsVisible = false;
        MoreComments.IsVisible = false;
        CommentsPane.Offset = default;
        CommentsStatus.Ready();
        if (commentsOpen && key != null) _ = FetchCommentsAsync();
    }

    private void CancelComments()
    {
        commentRequest?.Cancel();
        commentRequest = null;
        nextCommentPage = 0;
        SelectCommentTab(false);
    }

    private async void LoadMoreComments(object? sender, RoutedEventArgs args) => await FetchCommentsAsync();

    private async Task FetchCommentsAsync()
    {
        if (!lyricOpen || !commentsOpen || commentRequest != null || model is not { } shell || shell.Player.DisplayedPlayingSong is not { CanUseComments: true } row ||
            commentTrack is not { } key || row.CatalogIdentity != key) return;
        var page = nextCommentPage;
        if (page < 1) return;
        using var request = new CancellationTokenSource(DesignTokens.ProviderUiTimeout);
        commentRequest = request;
        MoreComments.IsEnabled = false;
        if (page == 1) CommentsStatus.Loading();
        try
        {
            var data = await ReadSongCommentsAsync(shell, row, page, request.Token);
            if (!lyricOpen || commentTrack != key || !ReferenceEquals(commentRequest, request)) return;
            request.Token.ThrowIfCancellationRequested();
            if (data == null || data.Latest.Length == 0 && data.Hot.Length == 0)
            {
                if (page == 1) CommentsStatus.Empty("第一条留言还没来。继续听歌吧。", "返回歌词", () => SelectCommentTab(false));
                nextCommentPage = -1;
                MoreComments.IsVisible = false;
                return;
            }

            CommentBadge.IsVisible = data.Total > 0;
            CommentCount.Text = data.Total.ToString("N0");
            if (page == 1)
            {
                if (data.Hot.Length > 0)
                {
                    HotComments.Children.Add(SectionHeading(data.PlatformHot ? "精彩评论" : "本页热评"));
                    foreach (var item in data.Hot) HotComments.Children.Add(CommentCard(item, row));
                }
                LatestComments.Children.Add(SectionHeading("最新评论"));
            }
            foreach (var item in data.Latest.Where(item => item.Id == 0 || shownComments.Add(item.Id)))
                LatestComments.Children.Add(CommentCard(item, row));
            CommentsStatus.Ready();
            MoreComments.Content = "加载更多评论";
            MoreComments.IsVisible = data.More;
            nextCommentPage = data.More ? page + 1 : -1;
            Program.Log("R2_DESKTOP_COMMENTS", new { page, total = data.Total, hot = data.Hot.Length, latest = data.Latest.Length, data.PlatformHot, data.Source });
        }
        catch (OperationCanceledException) when (!ReferenceEquals(commentRequest, request)) { }
        catch (Exception error)
        {
            if (ReferenceEquals(commentRequest, request))
            {
                if (page == 1) CommentsStatus.Error(FetchCommentsAsync);
                MoreComments.Content = "重试加载评论";
                MoreComments.IsVisible = page > 1;
                Program.Log("R2_DESKTOP_COMMENTS_FAILED", new { type = error.GetType().Name });
            }
        }
        finally
        {
            if (ReferenceEquals(commentRequest, request))
            {
                commentRequest = null;
                MoreComments.IsEnabled = true;
            }
        }
    }

    private static TextBlock SectionHeading(string title) =>
        new() { Text = title, Classes = { "section-title" }, FontWeight = FontWeight.SemiBold, Margin = new Thickness(2, 7, 0, 0) };

    private static async Task<DesktopCommentPage?> ReadSongCommentsAsync(ShellModel shell, TrackRow row, int page, CancellationToken ct)
    {
        if (row.IsNeteaseTrack)
        {
            if (row.NeteaseId <= 0) return null;
            var data = await shell.Adapter.GetNetease().CommentsAsync(row.NeteaseId, page, ct);
            static DesktopComment Map(HuayuanMusic.Provider.Netease.NeteaseComment item) => new(item.Id, item.Author,
                item.Time?.ToLocalTime().ToString("yyyy-MM-dd") ?? "", item.Body, item.Avatar, item.Likes);
            return new(data.Hot.Select(Map).ToArray(), data.Latest.Select(Map).ToArray(),
                data.Total, data.More, true, "netease", row.NeteaseId);
        }
        if (row.IsQqTrack)
        {
            if (row.QqSource is not { SongId: > 0 } qq) return null;
            var pageData = await shell.Adapter.GetQq().CommentsAsync(qq.SongId, page, "", ct);
            static DesktopComment MapQq(HuayuanMusic.Provider.Qq.QqComment item) =>
                new(item.Id, item.Author, item.Time, item.Body, item.Avatar, item.Likes);
            return new(pageData.Hot.Select(MapQq).ToArray(), pageData.Latest.Select(MapQq).ToArray(),
                pageData.Total, pageData.More, false, "qq", qq.SongId);
        }
        var key = row.CatalogIdentity;
        var id = key[(key.LastIndexOf(':') + 1)..];
        return await shell.Concept.DesktopCall((gateway, token) => gateway.ReadDesktopCommentsAsync(id, page, token), ct);
    }

    private Border CommentCard(DesktopComment item, TrackRow row)
    {
        var avatar = row.IsNeteaseTrack ? model!.NeteaseWorkspace.NeteaseArtwork(item.Avatar, 30)
            : row.IsQqTrack ? model!.QqWorkspace.QqArtwork(item.Avatar, 30)
            : model!.Concept.Cover(model.Concept.AccountKey, item.Avatar, 30);
        return BuildCommentCard(item, avatar);
    }

    private static Border BuildCommentCard(DesktopComment item, Control avatar)
    {
        var profile = new Grid { ColumnDefinitions = new ColumnDefinitions("30,*,Auto"), ColumnSpacing = 9 };
        profile.Children.Add(new Border { Child = avatar, Width = 30, Height = 30, CornerRadius = new CornerRadius(15), ClipToBounds = true });
        var identity = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        identity.Children.Add(new SelectableTextBlock
        {
            Text = string.IsNullOrWhiteSpace(item.Author) ? "音乐听众" : item.Author,
            FontWeight = FontWeight.SemiBold, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrWhiteSpace(item.Time))
            identity.Children.Add(new TextBlock { Text = item.Time, Classes = { "muted", "track-caption" }, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(identity, 1);
        profile.Children.Add(identity);
        if (item.Likes > 0)
        {
            var likes = new TextBlock { Text = $"赞 {item.Likes:N0}", Classes = { "muted", "track-caption" }, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(likes, 2);
            profile.Children.Add(likes);
        }
        var body = new SelectableTextBlock { Text = item.Body, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 23 };
        return new Border
        {
            Classes = { "comment-card" }, Padding = new Thickness(14, 12),
            Child = new StackPanel { Spacing = 8, Children = { profile, body } }
        };
    }
}
