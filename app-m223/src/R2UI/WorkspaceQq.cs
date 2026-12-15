using Avalonia.Controls;
using Avalonia.VisualTree;
using HuayuanMusic.Provider.Qq;

namespace HuayuanPreview.R2;

public sealed partial class WorkspaceState
{
    private CancellationTokenSource? qqSearch;
    private readonly List<TrackRow> qqRows = [];
    private readonly HashSet<string> qqMids = new(StringComparer.Ordinal);
    private StateViews? qqState;
    private Button? qqMore;
    private int qqPage;
    private string qqQuery = "";

    private (R2Page Catalog, R2Page Detail, R2Page Search, R2Page Queue, R2Page Gallery) InitializeQq(StackPanel nav)
    {
        var (home, playlist) = InitializeQqCatalog(nav);
        InitializeQqAccount(nav);
        InitializeQqArtistAlbums();
        var searchPage = SongPage("搜索结果", []);
        var controller = InteractionController.For(Lists[searchPage]);
        controller.IsOnlineSearch = true;
        controller.UseIncrementalItems = true;
        var state = emptySongPages[searchPage].Empty;
        qqState = state;
        state.Empty("搜索 QQ 音乐中的歌曲或歌手。", "输入关键词", FocusQqSearch);

        var more = MoreRowsButton(searchPage, () => SearchQqAsync(qqQuery, append: true));
        qqMore = more;

        Pages.Add(searchPage);
        var queue = new R2Page("混合队列", new QueuePreview { DataContext = Host });
        return (home, playlist, searchPage, queue, home);
    }

    private void FocusQqSearch() => Root.FindAncestorOfType<R2ShellView>()?.FocusSearch();

    internal async Task SearchQqAsync(string value, bool append = false, bool push = true)
    {
        if (qqState is null || qqMore is null) return;
        var query = value.Trim();
        if (query.Length == 0)
        {
            Host.Player.Notify("先输入要搜索的关键词");
            return;
        }
        if (CurrentPage != SearchPage) Navigate(SearchPage, push);
        heading.Text = "“" + query + "”的搜索结果";
        if (!append || query != qqQuery)
        {
            qqQuery = query;
            FilterText = query;
            qqPage = 0;
            qqRows.Clear();
            qqMids.Clear();
            Fill(SearchPage, []);
        }
        qqSearch?.Cancel();
        using var request = new CancellationTokenSource();
        qqSearch = request;
        if (qqRows.Count == 0)
        {
            qqState.IsVisible = true;
            qqState.Loading();
        }
        qqMore.IsVisible = false;
        try
        {
            var tracks = await Host.Adapter.GetQq().SearchAsync(qqQuery, qqPage + 1, request.Token);
            request.Token.ThrowIfCancellationRequested();
            qqPage++;
            qqRows.AddRange(tracks.Where(track => qqMids.Add(track.Mid)).Select(QqRow));
            Fill(SearchPage, qqRows);
            if (qqRows.Count == 0)
                qqState.Empty("没有找到相关歌曲，换个关键词试试。", "编辑关键词", FocusQqSearch);
            else
                qqState.Ready();
            qqMore.Content = "加载更多";
            qqMore.IsVisible = tracks.Length >= 30;
            Program.Log("QQ_SEARCH", new { page = qqPage, count = tracks.Length, total = qqRows.Count });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (request.IsCancellationRequested || !ReferenceEquals(qqSearch, request)) return;
            Program.Log("QQ_SEARCH_FAILED", new { type = error.GetType().Name, page = qqPage + 1 });
            if (qqRows.Count == 0)
                qqState.Empty("QQ 音乐暂时不可用，请检查网络后重试。", "重试", () => _ = SearchQqAsync(qqQuery));
            else
            {
                qqMore.Content = "加载失败，重试";
                qqMore.IsVisible = true;
            }
            qqState.IsVisible = qqRows.Count == 0;
        }
        finally
        {
            if (ReferenceEquals(qqSearch, request)) qqSearch = null;
        }
    }

    private TrackRow QqRow(QqTrack track) => new(new CoreTrack(0, CorePlaybackAdapter.QqPrefix + track.Mid,
        track.Title, track.Artist, track.Album, track.Seconds, track.Cover), this) { QqSource = track };

    private void CancelQqSearch()
    {
        if (qqSearch == null) return;
        qqSearch.Cancel();
        qqSearch = null;
        if (qqRows.Count == 0)
            qqState?.Empty("搜索已取消，可以重新搜索。", "编辑关键词", FocusQqSearch);
        if (qqMore != null) qqMore.IsVisible = qqRows.Count > 0;
    }
}
