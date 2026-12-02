using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace HuayuanPreview.R2;

// R40-B C: mini player bar. Same window, same chrome/drag/clamp rules; content swaps to a 480x72 bar.
public sealed partial class R2ShellView
{
    private Border? miniBar;
    private Control? miniShellRoot;
    private Button? miniRestore;
    private Window? miniWindow;
    private Win32Properties.CustomWndProcHookCallback? miniKeyHook;
    private TextBlock? miniTitle, miniSubtitle, miniTime;
    private ContentControl? miniCover;
    private PathIcon? miniPlayIcon;
    private CommitSlider? miniProgress, miniVolume;
    private bool miniMode;
    private WindowState miniStateBack;
    private double miniWidthBack, miniHeightBack, miniMinWidthBack, miniMinHeightBack;
    private TrackRow? miniCoverRow;

    private void InitializeMiniMode()
    {
        if (Content is not Control root) return;
        miniShellRoot = root;
        miniCover = new ContentControl { Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Center };
        miniTitle = new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        miniSubtitle = new TextBlock { FontSize = 11, Opacity = .7, TextTrimming = TextTrimming.CharacterEllipsis };
        // Time sits under the progress track so the star column still carries the title.
        miniTime = new TextBlock { FontSize = 10, Opacity = .62, Text = "0:00 / 0:00", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 1, 10, 0), FontFeatures = FontFeatureCollection.Parse("tnum") };
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { miniTitle, miniSubtitle } };

        var previous = MiniButton("上一首", "M4,3 H6 V17 H4 Z M17,3 L7,10 L17,17 Z", () => model?.Player.PlayPreviousCommand.Execute(null));
        miniPlayIcon = new PathIcon { Width = 15, Height = 15, Data = Geometry.Parse("M4,2 L15,10 L4,18 Z") };
        var play = new Button { Classes = { "icon" }, Width = 34, Height = 34, Content = miniPlayIcon, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(play, "播放或暂停");
        play.Click += (_, _) => model?.Player.TogglePlayPauseCommand.Execute(null);
        var next = MiniButton("下一首", "M3,2 L14,10 L3,18 Z M15,2 H17 V18 H15 Z", () => model?.Player.PlayNextCommand.Execute(null));
        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { previous, play, next } };

        miniProgress = new CommitSlider { Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center, Minimum = 0, Maximum = 1 };
        miniProgress.Submit = seconds => model?.Player.Seek(seconds) ?? Task.CompletedTask;
        miniVolume = new CommitSlider { Width = 60, Minimum = 0, Maximum = 1, SmallChange = .05, VerticalAlignment = VerticalAlignment.Center };
        miniVolume.Submit = value => model?.Player.SetVolume(value) ?? Task.CompletedTask;
        AutomationProperties.SetName(miniProgress, "迷你进度");
        AutomationProperties.SetName(miniVolume, "迷你音量");
        var restore = miniRestore = MiniButton("退出迷你模式", "M3,3 H12 V12 H3 Z M5,5 V10 H10 V5 Z M13,8 H17 V17 H8 V13", ToggleMiniMode);

        var progressStack = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            VerticalAlignment = VerticalAlignment.Center
        };
        progressStack.Children.Add(miniProgress);
        Grid.SetRow(miniTime, 1);
        progressStack.Children.Add(miniTime);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("50,*,Auto,112,60,Auto"),
            Margin = new Thickness(12, 0),
            VerticalAlignment = VerticalAlignment.Stretch
        };
        grid.Children.Add(miniCover);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        Grid.SetColumn(transport, 2);
        grid.Children.Add(transport);
        Grid.SetColumn(progressStack, 3);
        grid.Children.Add(progressStack);
        Grid.SetColumn(miniVolume, 4);
        grid.Children.Add(miniVolume);
        Grid.SetColumn(restore, 5);
        grid.Children.Add(restore);

        miniBar = new Border
        {
            Classes = { "glass", "glass-float" },
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(0),
            Margin = new Thickness(6),
            IsVisible = false,
            Child = grid
        };
        AutomationProperties.SetName(miniBar, "迷你播放条");
        // Detach the XAML root before re-parenting it, otherwise the logical tree rejects the move.
        Content = null;
        var host = new Panel { Background = Brushes.Transparent, Children = { root, miniBar } };
        host.AddHandler(PointerPressedEvent, MiniDrag, RoutingStrategies.Tunnel, handledEventsToo: true);
        Content = host;
        AttachedToVisualTree += (_, _) =>
        {
            miniWindow = TopLevel.GetTopLevel(this) as Window;
            if (miniWindow == null) return;
            if (OperatingSystem.IsWindows())
            {
                miniKeyHook = MiniWindowMessage;
                Win32Properties.AddWndProcHookCallback(miniWindow, miniKeyHook);
            }
            else
                miniWindow.AddHandler(KeyDownEvent, MiniKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (miniWindow != null && miniKeyHook != null)
                Win32Properties.RemoveWndProcHookCallback(miniWindow, miniKeyHook);
            else
                miniWindow?.RemoveHandler(KeyDownEvent, MiniKeyDown);
            miniKeyHook = null;
            miniWindow = null;
        };
    }

    private Button MiniButton(string name, string path, Action action)
    {
        var button = new Button { Classes = { "icon" }, Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Center };
        button.Content = new PathIcon { Width = 14, Height = 14, Data = Geometry.Parse(path) };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);

    private IntPtr MiniWindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const uint keyDown = 0x0100, systemKeyDown = 0x0104;
        if (message is not (keyDown or systemKeyDown) || wParam.ToInt64() != 'M' ||
            GetKeyState(0x11) >= 0 || GetKeyState(0x12) >= 0 || GetKeyState(0x10) < 0)
            return IntPtr.Zero;
        handled = true;
        if ((lParam.ToInt64() & (1L << 30)) == 0)
            Dispatcher.UIThread.Post(() =>
            {
                Program.Log("MINI_MODE", new { state = "shortcut" });
                ToggleMiniMode();
            });
        return IntPtr.Zero;
    }

    private void MiniKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.M || !args.KeyModifiers.HasFlag(KeyModifiers.Control) || !args.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
        args.Handled = true;
        ToggleMiniMode();
    }

    // R40-B fix: the whole bar drags the window. Controls keep their own press, everything else moves.
    private void MiniDrag(object? sender, PointerPressedEventArgs args)
    {
        if (!miniMode || TopLevel.GetTopLevel(this) is not Window window) return;
        if (!args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        for (var node = args.Source as Visual; node != null; node = node.GetVisualParent())
        {
            if (node is Button or Slider or Thumb or TextBox or ScrollBar) return;
            if (ReferenceEquals(node, sender)) break;
        }
        Program.Log("MINI_MODE", new { state = "drag-start" });
        window.BeginMoveDrag(args);
        args.Handled = true;
    }

    private void ToggleMiniMode(object? sender, RoutedEventArgs args) => ToggleMiniMode();

    private void ToggleMiniMode()
    {
        if (TopLevel.GetTopLevel(this) is not Window window) return;
        if (!miniMode)
        {
            miniStateBack = window.WindowState;
            miniWidthBack = window.Width;
            miniHeightBack = window.Height;
            miniMinWidthBack = window.MinWidth;
            miniMinHeightBack = window.MinHeight;
            if (window.WindowState != WindowState.Normal) window.WindowState = WindowState.Normal;
            miniMode = true;
            if (miniShellRoot != null) miniShellRoot.IsVisible = false;
            if (miniBar != null) miniBar.IsVisible = true;
            window.MinWidth = 420;
            window.MinHeight = 72;
            window.CanResize = false;
            window.Width = 480;
            window.Height = 72;
            miniRestore?.Focus();
            RefreshMini();
            if (miniBar != null && !DesignTokens.ShaderDegrade) miniBar.Classes.Add("glass-enter");
            Program.Log("MINI_MODE", new { state = "enter", width = window.Width, height = window.Height });
        }
        else
        {
            miniMode = false;
            if (miniBar != null) miniBar.IsVisible = false;
            if (miniShellRoot != null) miniShellRoot.IsVisible = true;
            window.CanResize = true;
            CurrentFilter.Focus();
            window.MinWidth = miniMinWidthBack;
            window.MinHeight = miniMinHeightBack;
            window.Width = miniWidthBack;
            window.Height = miniHeightBack;
            if (miniStateBack == WindowState.Maximized) window.WindowState = WindowState.Maximized;
            Program.Log("MINI_MODE", new { state = "exit", width = window.Width, height = window.Height });
        }
    }

    private void RefreshMini()
    {
        if (!miniMode || model?.Player is not { } player) return;
        if (miniTitle != null) miniTitle.Text = player.NowPlayingTitle;
        if (miniSubtitle != null) miniSubtitle.Text = player.NowPlayingCredit;
        if (miniTime != null) miniTime.Text = player.ProgressText;
        var row = player.DisplayedPlayingSong;
        if (miniCover != null && !ReferenceEquals(row, miniCoverRow))
        {
            miniCoverRow = row;
            miniCover.Content = row == null ? ArtworkPlaceholder.Create(48) : new TrackArtwork { DisplaySize = 48, DataContext = row };
        }
        if (miniPlayIcon != null)
            miniPlayIcon.Data = Geometry.Parse(player.IsPlayingAudio
                ? "M4,2 H7 V18 H4 Z M10,2 H13 V18 H10 Z"
                : "M4,2 L15,10 L4,18 Z");
        if (miniProgress != null)
        {
            miniProgress.Maximum = Math.Max(1, player.State.Duration);
            miniProgress.Sync(player.ProgressPosition);
        }
        miniVolume?.Sync(player.State.Volume);
    }
}
