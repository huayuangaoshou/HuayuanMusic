using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Web.WebView2.Core;

namespace HuayuanPreview.R2;

/// <summary>
/// R43-c: in-app QQ Music login window. Hosts Microsoft's WebView2 in a Win32 child window pinned over a
/// placeholder frame and lets the user log in on the official page. Only uin, qm_keyst and
/// the optional euin needed for favorite playlists enter the existing validation chain.
/// Missing runtime or a failed environment boot falls back to the paste-cookie form; nothing throws upward.
/// </summary>
internal sealed class QqWebLoginWindow : Window
{
    private const string LoginUrl = "https://y.qq.com/";
    private const string CookieUrl = "https://y.qq.com";
    private const string ProfileName = "qq-login";

    private readonly Func<string, CancellationToken, Task<bool>> adopt;
    private readonly Action<string> fallback;
    private readonly Border webFrame = new()
    {
        CornerRadius = new CornerRadius(12), ClipToBounds = true, Background = Brushes.White
    };
    private readonly TextBlock status = new()
    {
        Text = "正在启动内嵌登录…", Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(2) };
    private CoreWebView2Controller? controller;
    private IntPtr hostHandle;
    private PixelRect placed;
    private bool polling;
    private readonly CancellationTokenSource loginLifetime = new();
    private bool adopting;
    private bool cleanupStarted;

    private QqWebLoginWindow(Window owner, Func<string, CancellationToken, Task<bool>> adopt, Action<string> fallback)
    {
        this.adopt = adopt;
        this.fallback = fallback;
        Title = "登录 QQ 音乐";
        Width = 1040;
        Height = 780;
        MinWidth = 720;
        MinHeight = 520;
        CanResize = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = BuildBody();
        poll.Tick += (_, _) => _ = CheckAsync();
        LayoutUpdated += (_, _) => PositionSurface();
    }

    /// <summary>Returns null plus a human-readable reason when the embedded route cannot be used here.</summary>
    internal static QqWebLoginWindow? TryCreate(Window owner, Func<string, CancellationToken, Task<bool>> adopt, Action<string> fallback,
        out string reason)
    {
        reason = RuntimeProblem();
        return reason.Length > 0 ? null : new QqWebLoginWindow(owner, adopt, fallback);
    }

    private static string RuntimeProblem()
    {
        if (!OperatingSystem.IsWindows()) return "当前系统不支持内嵌登录";
        try
        {
            return string.IsNullOrWhiteSpace(CoreWebView2Environment.GetAvailableBrowserVersionString())
                ? "系统缺少 WebView2 运行时"
                : "";
        }
        catch (WebView2RuntimeNotFoundException) { return "系统缺少 WebView2 运行时"; }
        catch (Exception error) when (error is DllNotFoundException or BadImageFormatException
                                          or EntryPointNotFoundException or InvalidOperationException)
        { return "WebView2 组件不可用"; }
    }

    private Control BuildBody()
    {
        var close = new Button { Content = "关闭", Classes = { "glass-pill" }, IsCancel = true };
        close.Click += (_, _) => Close();
        var bar = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = DesignTokens.Space3 };
        bar.Children.Add(new TextBlock { Text = "QQ 音乐", Classes = { "track-title" } });
        Grid.SetColumn(status, 1);
        bar.Children.Add(status);
        Grid.SetColumn(close, 2);
        bar.Children.Add(close);

        webFrame.Child = new TextBlock
        {
            Text = "正在加载 QQ 音乐登录页…", Classes = { "muted" },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };

        var panel = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = DesignTokens.Space3 };
        panel.Children.Add(bar);
        Grid.SetRow(webFrame, 1);
        panel.Children.Add(webFrame);

        var root = new Border { Padding = new Thickness(DesignTokens.Space4) };
        root.Child = panel;
        return root;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        try
        {
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero) throw new InvalidOperationException("窗口句柄不可用");
            hostHandle = Win32ChildWindow.Create(handle, "HuayuanWebView2");
            PositionSurface();

            var environment = await QqWebViewEnvironment.GetAsync().ConfigureAwait(true);
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.ProfileName = ProfileName;
            var created = await environment.CreateCoreWebView2ControllerAsync(hostHandle, options).ConfigureAwait(true);
            created.BoundsMode = CoreWebView2BoundsMode.UseRasterizationScale;
            created.RasterizationScale = RenderScaling;
            created.CoreWebView2.Settings.IsStatusBarEnabled = false;
            created.CoreWebView2.NavigationCompleted += (_, args) => { if (args.IsSuccess) _ = CheckAsync(); };
            created.CoreWebView2.Navigate(LoginUrl);
            controller = created;
            ApplyBounds();
            status.Text = "请在窗口内用网页登录，成功后会自动关闭";
            poll.Start();
            Program.Log("QQ_WEBVIEW_READY", new { profile = ProfileName });
        }
        catch (Exception error)
        {
            Program.Log("QQ_WEBVIEW_FAILED", new { type = error.GetType().Name });
            QqWebViewEnvironment.ResetAfterFailure();
            Fallback("内嵌登录启动失败，已切换到粘贴 Cookie 登录");
        }
    }

    // Pin the WebView2 child window over the frame; called from every layout pass, moved only on change.
    private void PositionSurface()
    {
        if (hostHandle == IntPtr.Zero || !IsVisible) return;
        if (webFrame.TranslatePoint(new Point(0, 0), this) is not { } origin) return;
        var scale = RenderScaling;
        var rect = new PixelRect(
            (int)Math.Round(origin.X * scale), (int)Math.Round(origin.Y * scale),
            Math.Max(1, (int)Math.Round(webFrame.Bounds.Width * scale)),
            Math.Max(1, (int)Math.Round(webFrame.Bounds.Height * scale)));
        if (rect == placed) return;
        placed = rect;
        Win32ChildWindow.Place(hostHandle, rect.X, rect.Y, rect.Width, rect.Height);
        ApplyBounds();
    }

    private void ApplyBounds()
    {
        if (controller is null) return;
        // UseRasterizationScale: Bounds are logical pixels, the same unit Avalonia lays out in.
        controller.Bounds = new System.Drawing.Rectangle(0, 0,
            Math.Max(1, (int)Math.Round(webFrame.Bounds.Width)),
            Math.Max(1, (int)Math.Round(webFrame.Bounds.Height)));
    }

    private void Fallback(string message)
    {
        poll.Stop();
        if (cleanupStarted) return;
        cleanupStarted = true;
        loginLifetime.Cancel();
        loginLifetime.Dispose();
        fallback(message);
        Close();
    }

    // Adopt the minimum login cookies and the optional identity for favorite playlists.
    private async Task CheckAsync()
    {
        if (polling || adopting || cleanupStarted) return;
        if (controller?.CoreWebView2 is not { } core) return;
        polling = true;
        try
        {
            var cookies = await core.Profile.CookieManager.GetCookiesAsync(CookieUrl).ConfigureAwait(true);
            string? uin = null;
            string? musicUin = null;
            string? key = null;
            string? euin = null;
            foreach (var cookie in cookies)
            {
                if (cookie.Name is "uin" or "qqmusic_uin")
                {
                    if (!IsUin(cookie.Value)) return;
                    var previous = cookie.Name == "uin" ? uin : musicUin;
                    if (previous is not null && previous != cookie.Value) return;
                    if (cookie.Name == "uin") uin = cookie.Value;
                    else musicUin = cookie.Value;
                }
                else if (cookie.Name == "qm_keyst" && IsCookieValue(cookie.Value)) key ??= cookie.Value;
                else if (cookie.Name == "euin" && IsCookieValue(cookie.Value)) euin ??= cookie.Value;
            }
            uin ??= musicUin;
            if (uin is null || key is null) return;
            if (cleanupStarted) return;
            adopting = true;
            Program.Log("QQ_WEBVIEW_COOKIE", new {
                names = cookies.Select(cookie => cookie.Name).Distinct(StringComparer.Ordinal).Order().ToArray(),
                hasEuIn = euin is not null
            });
            var header = $"uin={uin}; qm_keyst={key}";
            if (musicUin is not null) header += $"; qqmusic_uin={musicUin}";
            if (euin is not null) header += $"; euin={euin}";
            var accepted = await adopt(header, loginLifetime.Token).ConfigureAwait(true);
            if (cleanupStarted) return;
            if (accepted)
            {
                Close();
                return;
            }
            adopting = false;
            status.Text = "网页登录信息校验未通过，请在页面内重新登录";
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ObjectDisposedException
                                          or HttpRequestException or IOException)
        {
            Program.Log("QQ_WEBVIEW_POLL_FAILED", new { type = error.GetType().Name });
        }
        finally
        {
            polling = false;
        }
    }

    // y.qq.com hands out uin as "o0123456789"; ImportCookieAsync strips the prefix, so accept both forms.
    private static bool IsCookieValue(string value) =>
        value.Length is > 0 and <= 4096 && value.All(c => c is >= '!' and <= '~' && c is not (';' or '"'));

    private static bool IsUin(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        var digits = value[0] is 'o' or 'O' ? value[1..] : value;
        return digits.Length is >= 5 and <= 12 && digits.All(char.IsAsciiDigit);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (cleanupStarted)
        {
            base.OnClosing(e);
            return;
        }
        e.Cancel = true;
        _ = CleanupAsync();
    }

    private Task CleanupAsync()
    {
        if (cleanupStarted) return Task.CompletedTask;
        cleanupStarted = true;
        poll.Stop();
        var closing = controller;
        controller = null;
        try { closing?.CoreWebView2?.Profile.CookieManager.DeleteAllCookies(); }
        catch (Exception error) when (error is COMException or InvalidOperationException or ObjectDisposedException
                                          or IOException)
        {
            Program.Log("QQ_WEBVIEW_COOKIE_CLEAR_FAILED", new { type = error.GetType().Name });
        }
        try { closing?.Close(); }
        catch (Exception error) when (error is COMException or InvalidOperationException) { }
        if (hostHandle != IntPtr.Zero)
        {
            Win32ChildWindow.Destroy(hostHandle);
            hostHandle = IntPtr.Zero;
        }
        Program.Log("QQ_WEBVIEW_CLOSED", new { });
        Close();
        return Task.CompletedTask;
    }
}

internal static class QqWebViewEnvironment
{
    private static Task<CoreWebView2Environment>? boot;

    internal static string UserDataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HuayuanMusic-M223", "webview2");

    internal static Task<CoreWebView2Environment> GetAsync() =>
        boot ??= CoreWebView2Environment.CreateAsync(null, UserDataFolder, null);

    internal static void ResetAfterFailure()
    {
        if (boot is { IsFaulted: true }) boot = null;
    }
}

/// <summary>Minimal registered child window so WebView2 gets a real parent HWND inside our window.</summary>
internal static class Win32ChildWindow
{
    private const int WsChild = 0x40000000;
    private const int WsVisible = 0x10000000;
    private const int WsClipChildren = 0x02000000;
    private const int WsClipSiblings = 0x04000000;
    private const int CsHRedraw = 0x0002;
    private const int CsVRedraw = 0x0001;
    private const int SwpNoZOrder = 0x0004;
    private const int SwpNoActivate = 0x0010;
    private const int SwpShowWindow = 0x0040;

    private static readonly string ClassName = "HuayuanWebViewHost-" + Guid.NewGuid().ToString("N");
    private static WndProcDelegate? proc;
    private static IntPtr atom;

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    internal static IntPtr Create(IntPtr parent, string title)
    {
        if (atom == IntPtr.Zero) Register();
        var hwnd = CreateWindowExW(0, atom, title, WsChild | WsVisible | WsClipChildren | WsClipSiblings,
            0, 0, 640, 480, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
            throw new InvalidOperationException($"无法创建 WebView2 宿主窗口 (Win32 {Marshal.GetLastWin32Error()})");
        return hwnd;
    }

    internal static void Place(IntPtr hwnd, int x, int y, int width, int height) =>
        SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, SwpNoZOrder | SwpNoActivate | SwpShowWindow);

    private static void Register()
    {
        proc = DefWindowProcW;
        var descriptor = new WndClassExW
        {
            Size = Marshal.SizeOf<WndClassExW>(),
            Style = CsHRedraw | CsVRedraw,
            Instance = GetModuleHandleW(null),
            Proc = Marshal.GetFunctionPointerForDelegate(proc),
            ClassName = ClassName
        };
        atom = new IntPtr(RegisterClassExW(ref descriptor));
        if (atom == IntPtr.Zero)
            throw new InvalidOperationException($"无法注册 WebView2 宿主窗口类 (Win32 {Marshal.GetLastWin32Error()})");
    }

    internal static void Destroy(IntPtr hwnd) => DestroyWindow(hwnd);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassExW
    {
        public int Size;
        public int Style;
        public IntPtr Proc;
        public int ClsExtra;
        public int WndExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr SmallIcon;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassExW descriptor);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, IntPtr className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? module);
}
