using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using HuayuanMusic.Provider.Netease;

namespace HuayuanPreview.R2;

public partial class R2ShellView
{
    private R2Page? neteasePage;

    private void OpenNetease(object? sender, RoutedEventArgs args)
    {
        if (model is not { } shell || !Program.Desktop) return;
        neteasePage ??= new R2Page("网易云音乐", new NeteasePage(shell));
        if (!ReferenceEquals(shell.Workspace, shell.LocalWorkspace)) shell.Switch(shell.LocalWorkspace);
        shell.Workspace.Navigate(neteasePage);
    }
}

internal sealed class NeteasePage : Grid
{
    private readonly ShellModel shell;
    private readonly TextBox query = new() { PlaceholderText = "搜索网易云音乐", MaxLength = 120, MinWidth = 220 };
    private readonly TextBlock status = new() { Text = "游客模式 · 可以直接搜索和播放", Classes = { "muted" } };
    private readonly ListBox results = new() { MinHeight = 160 };
    private readonly ComboBox playlists = new() { PlaceholderText = "选择歌单", MinWidth = 180, IsVisible = false };
    private readonly ContentControl qr = new() { HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false };
    private CancellationTokenSource? active;

    internal NeteasePage(ShellModel shell)
    {
        this.shell = shell;
        Margin = new(24, 0, 24, 16);
        RowDefinitions = new("Auto,*");
        RowSpacing = 12;
        var search = Button("搜索", Search);
        var searchBar = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        searchBar.Children.Add(query);
        SetColumn(search, 1);
        searchBar.Children.Add(search);
        var controls = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        controls.Children.Add(Button("播放所选", Play));
        controls.Children.Add(Button("扫码登录", SignIn));
        controls.Children.Add(Button("我的歌单", LoadPlaylists));
        controls.Children.Add(Button("退出网易云账号", SignOut));
        controls.Children.Add(Button("停用网易云音乐", Disable));
        controls.Children.Add(playlists);
        Children.Add(new StackPanel { Spacing = 8, Children = { searchBar, controls, status, qr } });
        SetRow(results, 1);
        Children.Add(results);
        query.KeyDown += (_, args) => { if (args.Key == Key.Enter) { Search(); args.Handled = true; } };
        results.DoubleTapped += (_, _) => Play();
        results.KeyDown += (_, args) => { if (args.Key == Key.Enter) { Play(); args.Handled = true; } };
        playlists.SelectionChanged += (_, _) => SelectPlaylist();
        AttachedToVisualTree += (_, _) => shell.Adapter.NeteaseNotice += Notice;
        DetachedFromVisualTree += (_, _) =>
        {
            shell.Adapter.NeteaseNotice -= Notice;
            active?.Cancel();
            HideQr();
        };
    }

    private static Button Button(string title, Action run)
    {
        var button = new Button { Content = title };
        button.Click += (_, _) => run();
        return button;
    }

    private void Notice(string message)
    {
        status.Text = message;
        if (!shell.Adapter.GetNetease().HasSession)
        {
            playlists.ItemsSource = null;
            playlists.IsVisible = false;
        }
    }

    private void Search()
    {
        if (query.Text?.Trim() is not { Length: > 0 } text) { query.Focus(); return; }
        _ = RunAsync("正在搜索…", async (provider, ct) =>
        {
            var songs = await provider.SearchAsync(text, ct);
            ct.ThrowIfCancellationRequested();
            results.ItemsSource = songs;
            status.Text = songs.Length == 0 ? "没有找到相关歌曲" : $"找到 {songs.Length} 首歌曲";
        });
    }

    private void Play()
    {
        if (results.SelectedItem is NeteaseTrack song)
            shell.Player.Submit("play", () => shell.Adapter.PlayNeteaseAsync(song));
    }

    private void SignIn() => _ = RunAsync("正在获取二维码…", async (provider, ct) =>
    {
        var key = await provider.CreateQrAsync(ct);
        ct.ThrowIfCancellationRequested();
        qr.Content = new NeteaseQr($"https://music.163.com/login?codekey={Uri.EscapeDataString(key)}");
        qr.IsVisible = true;
        status.Text = "请使用网易云音乐 App 扫码";
        for (var attempt = 0; attempt < 90; attempt++)
        {
            await Task.Delay(2000, ct);
            var result = await provider.PollQrAsync(key, ct);
            ct.ThrowIfCancellationRequested();
            if (result is { Code: 803, Session: { } session })
            {
                shell.Adapter.StoreNeteaseSession(provider, session);
                status.Text = "网易云音乐已登录";
                return;
            }
            if (result.Code == 802) status.Text = "已扫码，请在手机上确认";
            if (result.Code is 800 or 803) break;
        }
        status.Text = "二维码已失效，请重新获取";
    });

    private void LoadPlaylists()
    {
        if (!shell.Adapter.GetNetease().HasSession) { status.Text = "请先扫码登录网易云音乐"; return; }
        _ = RunAsync("正在读取歌单…", async (provider, ct) =>
        {
            var lists = await provider.PlaylistsAsync(ct);
            ct.ThrowIfCancellationRequested();
            playlists.ItemsSource = lists;
            playlists.IsVisible = lists.Length > 0;
            status.Text = lists.Length > 0 ? "选择要查看的歌单" : "暂无歌单";
        });
    }

    private void SelectPlaylist()
    {
        if (playlists.SelectedItem is not NeteasePlaylist selected) return;
        _ = RunAsync("正在读取歌曲…", async (provider, ct) =>
        {
            var songs = await provider.PlaylistTracksAsync(selected.Id, ct);
            ct.ThrowIfCancellationRequested();
            results.ItemsSource = songs;
            status.Text = songs.Length == 0 ? "歌单没有歌曲" : $"{selected.Name} · {songs.Length} 首";
        });
    }

    private void SignOut()
    {
        active?.Cancel();
        HideQr();
        try
        {
            shell.Adapter.SignOutNetease();
            playlists.ItemsSource = null;
            playlists.IsVisible = false;
            results.ItemsSource = null;
            status.Text = "已退出网易云账号，可以继续以游客身份使用";
        }
        catch (IOException) { status.Text = "无法移除本机保存的登录，请重试"; }
        catch (UnauthorizedAccessException) { status.Text = "无法移除本机保存的登录，请重试"; }
    }

    private void Disable()
    {
        active?.Cancel();
        HideQr();
        shell.Adapter.DisableNetease();
        playlists.ItemsSource = null;
        playlists.IsVisible = false;
        results.ItemsSource = null;
        status.Text = "已停止网易云音乐，再次搜索即可启用";
    }

    private async Task RunAsync(string loading, Func<NeteaseProvider, CancellationToken, Task> work)
    {
        active?.Cancel();
        using var request = new CancellationTokenSource();
        active = request;
        status.Text = loading;
        HideQr();
        try { await work(shell.Adapter.GetNetease(), request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested)
                status.Text = shell.Adapter.GetNetease().HasSession
                    ? "网易云音乐暂时不可用，请稍后重试" : "操作未完成，仍可作为游客搜索";
            Program.Log("NETEASE_ACTION_FAILED", new { type = error.GetType().Name });
        }
        finally
        {
            if (ReferenceEquals(active, request))
            {
                active = null;
                HideQr();
            }
        }
    }

    private void HideQr()
    {
        qr.IsVisible = false;
        qr.Content = null;
    }
}
