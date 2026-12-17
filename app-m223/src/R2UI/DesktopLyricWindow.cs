using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using PathShape = Avalonia.Controls.Shapes.Path;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AvaloniaLyrics;
using KugouAvaloniaPlayer.Services.DesktopLyric;

namespace HuayuanPreview.R2;

internal sealed partial class DesktopLyricWindow : Window
{
    internal const double ShadowGutter = 24;

    private readonly DesktopLyricLine current = new(Brushes.White) { AnimateInComposition = true };
    private readonly DesktopLyricLine outgoing = new(Brushes.White);
    private readonly Grid currentBand = new() { Margin = new Thickness(0, 2) };
    private readonly TranslateTransform currentShift = new();
    private readonly TranslateTransform outgoingShift = new();
    private double transitionStart, transitionDuration;
    private bool skipTransition;

    private readonly DesktopLyricLine translation = new(new SolidColorBrush(DesignTokens.LyricTranslation)) { Secondary = true, AnimateInComposition = true };
    private readonly DesktopLyricLine previousLine = new(new SolidColorBrush(DesignTokens.LyricContext)) { Secondary = true };
    private readonly DesktopLyricLine next = new(new SolidColorBrush(DesignTokens.LyricContext)) { Secondary = true };
    private readonly Button translationButton;
    private DesktopLyricOptions appearance;
    private DesktopLyricBackground backgroundMode;
    private bool hasTranslation;
    private int renderedLine = -1;
    private bool showTranslation;
    private const double SideWidth = 116, TransportWidth = 128, GroupGap = 12, ToolPadding = 14;
    private const double FullToolbarWidth = TransportWidth + 2 * (SideWidth + GroupGap + ToolPadding);
    private readonly Border typographyPod, utilitiesPod;
    private readonly List<Button> toolbarButtons = [];
    private PlacementMode tipPlacement = PlacementMode.Top;
    private readonly DispatcherTimer expandTools = new() { Interval = TimeSpan.FromMilliseconds(550) };
    private readonly Border tools;
    private readonly Window toolbarWindow;
    private readonly StackPanel labels;
    private readonly Grid layout = new() { Background = null };
    private readonly Border backgroundPlate = new() { Classes = { "desktop-lyric-plate" }, IsHitTestVisible = false };
    private readonly PathShape playIcon;
    private readonly Window reference;
    private static readonly Geometry PlayIcon = Geometry.Parse("M12,8 L25,16 L12,24 Z");
    private static readonly Geometry PauseIcon = Geometry.Parse("M10,9 H14 V23 H10 Z M18,9 H22 V23 H18 Z");
    private const string LockIcon = "M8,11 L8,8 A4,4 0 0 1 16,8 L16,11 M5.5,11 L18.5,11 L18.5,20 L5.5,20 Z";
    private readonly DesktopLyricMousePassthroughService passthrough = new();
    private readonly DispatcherTimer renderClock = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private bool raisedTimerResolution;
    private static readonly TimeSpan HideToolsDelay = TimeSpan.FromMilliseconds(320);
    private readonly DispatcherTimer saveDelay = new() { Interval = TimeSpan.FromMilliseconds(360) };
    private readonly DispatcherTimer hideTools = new() { Interval = HideToolsDelay };
    private IReadOnlyList<LyricLine> lyrics = [];
    private string empty = "播放一首歌曲后显示歌词";
    private double anchorPosition;
    private long anchorTimestamp = Stopwatch.GetTimestamp();
    private bool running;
    private double fontSize;
    private bool placed;
    private IPointer? dragPointer;
    private Point grabOffset;
    // Keep the preferred centre and top separate from temporary edge clamping.
    private PixelPoint preferredAnchor;
    private bool reflowPending;
    private bool toolbarClosed;

    internal bool Locked { get; private set; }
    private bool serif;
    internal event Action<DesktopLyricOptions>? PreferencesChanged;
    internal event Action? LockChanged;

    internal DesktopLyricWindow(Window reference, CorePresentation player, DesktopLyricOptions preferences,
        bool showTranslation, Action toggleTranslation)
    {
        this.reference = reference;
        appearance = preferences;
        this.showTranslation = showTranslation;
        Title = "HuayuanMusic 桌面歌词";
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = null;

        // Equal side widths keep the transport centred when translation or locking is unavailable.
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = GroupGap, Background = null };
        var pods = new List<Border>();
        StackPanel Group(double width, double height)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var pod = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(height / 2),
                VerticalAlignment = VerticalAlignment.Center, Child = row };
            pods.Add(pod);
            commands.Children.Add(pod);
            return row;
        }
        var typography = Group(SideWidth, 40);
        var transport = Group(TransportWidth, 48);
        var utilities = Group(SideWidth, 40);
        typographyPod = pods[0];
        utilitiesPod = pods[2];
        SetExtrasVisible(false);
        var hoverStyle = new Style(s => s.OfType<Button>().Class(":pointerover").Template()
            .OfType<ContentPresenter>().Name("PART_ContentPresenter"));
        hoverStyle.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, new DynamicResourceExtension("LyricToolbarHover")));
        commands.Styles.Add(hoverStyle);
        var playHover = new Style(s => s.OfType<Button>().Class("lyric-play").Class(":pointerover").Template()
            .OfType<ContentPresenter>().Name("PART_ContentPresenter"));
        playHover.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, new SolidColorBrush(DesignTokens.BrandIris)));
        commands.Styles.Add(playHover);
        Button Add(StackPanel group, object label, string accessible, Action action)
        {
            var button = new Button
            {
                Content = label is string text ? new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : label,
                VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0), BorderThickness = new Thickness(0), Width = 32, Height = 32,
                CornerRadius = new CornerRadius(999), Background = Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(button, accessible);
            toolbarButtons.Add(button);
            PlaceTip(button);
            ToolTip.SetTip(button, accessible);
            button.Click += (_, _) => action();
            group.Children.Add(button);
            return button;
        }
        static PathShape Icon(string path) => new()
        {
            Data = Geometry.Parse(path), Width = 24, Height = 24, Stretch = Stretch.None,
            StrokeThickness = 1.7, StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        Add(typography, "A−", "减小歌词字号", () => AdjustFont(-2));
        Add(typography, "A+", "增大歌词字号", () => AdjustFont(2));
        translationButton = Add(typography, "译", "显示或隐藏桌面歌词译文", () =>
        {
            if (appearance.LocalTranslation is not bool local) { toggleTranslation(); return; }
            appearance = appearance with { LocalTranslation = !local };
            SetShowTranslation(this.showTranslation);
            ScheduleSave();
        });
        translationButton.IsVisible = false;

        Add(transport, Icon("M18,5 L8,12 L18,19 Z M5,5 V19"), "桌面歌词上一首", () => player.PlayPreviousCommand.Execute(null));
        playIcon = new PathShape
        {
            Width = 32, Height = 32, Stretch = Stretch.None, Data = PlayIcon,
            Fill = Brushes.White, StrokeThickness = 0, IsHitTestVisible = false
        };
        var playButton = Add(transport, new Canvas { Width = 32, Height = 32, Children = { playIcon } },
            "桌面歌词播放或暂停", () => player.TogglePlayPauseCommand.Execute(null));
        playButton.Width = playButton.Height = 38;
        playButton.Classes.Add("lyric-play");
        Add(transport, Icon("M6,5 L16,12 L6,19 Z M19,5 V19"), "桌面歌词下一首", () => player.PlayNextCommand.Execute(null));

        if (passthrough.IsSupported)
            Add(utilities, Icon(LockIcon), "锁定桌面歌词并穿透鼠标", () => SetLocked(!Locked));
        Add(utilities, Icon("M4,11 C4,7 7,4 12,4 C16.4,4 20,7.6 20,12 C20,16.4 16.4,20 12,20 C9,20 6.4,18.5 5,16 M4,6 V11 H9"),
            "重置桌面歌词位置和字号", ResetAppearance);
        Add(utilities, Icon("M6,6 L18,18 M18,6 L6,18"), "关闭桌面歌词", Close);

        tools = new Border
        {
            Padding = new Thickness(ToolPadding, 12), Child = commands, Background = Brushes.Transparent, Opacity = 0
        };
        if (!DesignTokens.ShaderDegrade && !DesktopPreferences.Behavior.ReduceStageMotion)
        {
            foreach (var element in new[] { tools, typographyPod, utilitiesPod })
                element.Transitions = [new DoubleTransition { Property = OpacityProperty,
                    Duration = DesignTokens.MotionEffectsFast.Duration, Easing = DesignTokens.MotionEffectsFast.Curve }];
        }
        labels = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(ShadowGutter), Background = null, Spacing = 4
        };
        current.RenderTransform = currentShift;
        outgoing.RenderTransform = outgoingShift;
        outgoing.IsHitTestVisible = false;
        outgoing.IsVisible = false;
        currentBand.Children.Add(new Canvas { IsHitTestVisible = false, Children = { outgoing } });
        currentBand.Children.Add(current);
        currentBand.SizeChanged += (_, _) => CenterOutgoingLine();
        labels.Children.Add(previousLine);
        labels.Children.Add(currentBand);
        labels.Children.Add(translation);
        labels.Children.Add(next);
        toolbarWindow = new Window
        {
            Title = "桌面歌词工具条", Content = tools, Topmost = true, ShowActivated = false,
            ShowInTaskbar = false, WindowDecorations = WindowDecorations.None, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.Manual, SizeToContent = SizeToContent.WidthAndHeight,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent], Background = null
        };
        layout.Children.Add(labels);
        Content = layout;
        backgroundMode = DesktopPreferences.Behavior.LyricBackground;
        if (OperatingSystem.IsWindows())
        {
            // A borderless popup avoids the Win32 minimum size of an overlapped window.
            const uint popupStyle = 0x80000000;
            Win32Properties.AddWindowStylesCallback(this, (style, extendedStyle) => (style | popupStyle, extendedStyle));
        }
        BindInteraction(layout);
        BindInteraction(tools);
        WindowFrameMeter.Attach(this, "desktop_lyric");
        WindowFrameMeter.Attach(toolbarWindow, "toolbar");
        toolbarWindow.Resized += (_, _) => PositionToolbar();
        toolbarWindow.Closed += (_, _) =>
        {
            toolbarClosed = true;
            expandTools.Stop();
            hideTools.Stop();
        };

        ApplyAppearance(preferences);
        Opened += (_, _) =>
        {
            UpdateFont();
            RenderLyrics();
            Place(preferences.X is int x && preferences.Y is int y ? new PixelPoint(x, y) : null);
            placed = true;
            if (appearance.Wallpaper == WallpaperTone.Auto) RefreshWallpaper();
            Screens.Changed += OnScreensChanged;
            new DesktopLyricWindowChromeService().HideFromWindowSwitcher(this);
            if (preferences.Locked && passthrough.IsSupported) SetLocked(true);
            else ApplyWindowInteraction();
            UpdateFallbackClock();
            Program.Log("R27_LYRIC_RENDERER", new { composition = current.UsesComposition });
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsVisible) return;
                PreferencesChanged?.Invoke(Capture(true));
                Program.Log("R2_DESKTOP_LYRIC_OPEN", new
                {
                    transparent = ActualTransparencyLevel == WindowTransparencyLevel.Transparent,
                    topmost = Topmost, taskbar = ShowInTaskbar
                });
            }, DispatcherPriority.Loaded);
        };
        void RefreshToolbarTheme()
        {
            var dark = ActualThemeVariant == ThemeVariant.Dark;
            toolbarWindow.RequestedThemeVariant = ActualThemeVariant;
            foreach (var pod in pods)
            {
                pod.Background = new SolidColorBrush(dark ? DesignTokens.DarkSurface : DesignTokens.LightSurface, .96);
                pod.BoxShadow = BoxShadows.Parse(dark ? "0 3 10 0 #64101726" : "0 3 10 0 #300F172A");
            }
            var foreground = new SolidColorBrush(dark ? DesignTokens.DarkText : DesignTokens.LightText);
            var hoverBrush = new SolidColorBrush(dark ? DesignTokens.LyricIris : DesignTokens.BrandIris, .18);
            playButton.Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = new() { new(DesignTokens.AccentStrong, 0), new(DesignTokens.BrandIris, .5), new(DesignTokens.BrandBlue, 1) }
            };
            commands.Resources["LyricToolbarHover"] = hoverBrush;
            foreach (var button in toolbarButtons)
            {
                button.Foreground = foreground;
                if (button.Content is PathShape icon) icon.Stroke = foreground;
            }
        }
        RefreshToolbarTheme();
        ActualThemeVariantChanged += (_, _) => RefreshToolbarTheme();
        PositionChanged += (_, _) => PositionToolbar();
        SizeChanged += (_, _) => PositionToolbar();
        ScalingChanged += (_, _) =>
        {
            current.InvalidateArrange();
            translation.InvalidateArrange();
            QueueDisplayReflow();
        };
        labels.SizeChanged += (_, _) => PositionToolbar();
        var renderCensus = new TimerCensus("lyricRender", renderClock);
        renderClock.Tick += (_, _) => { using var timing = renderCensus.Measure(); RenderLyrics(); };
        saveDelay.Tick += (_, _) => { saveDelay.Stop(); PreferencesChanged?.Invoke(Capture(true)); };
        expandTools.Tick += (_, _) =>
        {
            expandTools.Stop();
            if (!toolbarClosed && toolbarWindow.IsVisible && !Locked && dragPointer == null &&
                (layout.IsPointerOver || tools.IsPointerOver))
                SetExtrasVisible(true);
        };
        hideTools.Tick += (_, _) =>
        {
            hideTools.Stop();
            if (!Locked && dragPointer == null && !layout.IsPointerOver && !tools.IsPointerOver)
                ShowTools(false);
        };
        Closed += (_, _) =>
        {
            Screens.Changed -= OnScreensChanged;
            StopWallpaper();
            StopFallbackClock();
            renderCensus.Flush();
            StopLineTransition();
            saveDelay.Stop();
            expandTools.Stop();
            hideTools.Stop();
            EndDrag();
            if (!toolbarClosed) toolbarWindow.Close();
            current.SetLine(null);
            translation.SetLine(null);
            next.SetLine(null);
            previousLine.SetLine(null);
        };
    }

    internal void SetBackgroundMode(DesktopLyricBackground mode)
    {
        backgroundMode = mode;
        UpdatePlate();
        RefreshWallpaper();
    }

    private void UpdatePlate()
    {
        if (appearance.PureMode || backgroundMode == DesktopLyricBackground.Transparent)
            layout.Children.Remove(backgroundPlate);
        else if (!layout.Children.Contains(backgroundPlate))
            layout.Children.Insert(0, backgroundPlate);
    }

    private void BindInteraction(Control surface)
    {
        surface.PointerEntered += (_, _) => EnterToolbarArea();
        surface.PointerPressed += (_, args) =>
        {
            if (!args.GetCurrentPoint(surface).Properties.IsRightButtonPressed || Locked || toolbarClosed) return;
            EnterToolbarArea();
            SetExtrasVisible(true);
            args.Handled = true;
        };
        surface.PointerExited += (_, _) => ScheduleToolbarHide();
        surface.AddHandler(PointerPressedEvent, StartDrag, RoutingStrategies.Bubble, handledEventsToo: false);
        surface.PointerMoved += MoveDrag;
        surface.PointerReleased += (_, args) =>
        {
            if (dragPointer == args.Pointer) EndDrag();
        };
        surface.PointerCaptureLost += (_, _) =>
        {
            dragPointer = null;
            ScheduleToolbarHide();
        };
    }

    private void SetExtrasVisible(bool visible)
    {
        expandTools.Stop();
        // Collapse the actual window as well; hidden side controls must not intercept desktop clicks.
        typographyPod.IsVisible = utilitiesPod.IsVisible = visible;
        typographyPod.Opacity = utilitiesPod.Opacity = visible ? 1 : 0;
    }

    private void EnterToolbarArea()
    {
        if (toolbarClosed || Locked || dragPointer != null || !IsVisible) return;
        hideTools.Stop();
        ShowTools(true);
        if (!typographyPod.IsVisible && !expandTools.IsEnabled) expandTools.Start();
    }

    private void ScheduleToolbarHide()
    {
        if (toolbarClosed || !IsVisible || Locked || dragPointer != null || !toolbarWindow.IsVisible) return;
        hideTools.Stop();
        hideTools.Start();
    }

    private void ApplyWindowInteraction()
    {
        layout.Background = Locked ? null : Brushes.Transparent;
        if (passthrough.IsSupported)
            passthrough.Apply(this, Locked ? DesktopLyricHitTestLayout.Transparent : DesktopLyricHitTestLayout.FullWindow);
        // Like the reference overlay, the host and tray provide the unlock action.
        if (Locked)
        {
            hideTools.Stop();
            ShowTools(false);
        }
        else
        {
            ScheduleToolbarHide();
        }
    }

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint BeginTimerPeriod(uint milliseconds);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint EndTimerPeriod(uint milliseconds);

    internal DesktopLyricOptions Capture(bool visible) => appearance with
    {
        Visible = visible, Locked = Locked, X = Position.X, Y = placed ? preferredAnchor.Y : Position.Y,
        CenterX = placed ? preferredAnchor.X : null, FontSize = fontSize, Serif = serif
    };

    internal void Sync(PlaybackSnapshot snapshot)
    {
        if (!running && !snapshot.Playing && anchorPosition == snapshot.Position) return;
        var predicted = PlaybackPosition;
        skipTransition = !running || !snapshot.Playing || Math.Abs(snapshot.Position - predicted) > .25;
        if (Math.Abs(snapshot.Position - predicted) > .25) StopLineTransition();
        anchorPosition = snapshot.Position;
        anchorTimestamp = Stopwatch.GetTimestamp();
        if (running != snapshot.Playing)
        {
            running = snapshot.Playing;
            playIcon.Data = running ? PauseIcon : PlayIcon;
        }
        if (lyrics.Count != 0)
        {
            PublishPlaybackClock();
            RenderLyrics();
        }
        skipTransition = false;
    }

    private void PublishPlaybackClock()
    {
        var clock = new DesktopLyricLine.PlaybackClock(anchorPosition, anchorTimestamp, running,
            DesktopPreferences.Behavior.ReduceStageMotion || appearance.Preset == LyricPreset.Minimal);
        current.PublishClock(clock);
        translation.PublishClock(clock);
    }

    private void UpdateFallbackClock()
    {
        var position = PlaybackPosition;
        bool softwareActive = !current.UsesComposition && (current.NeedsFrames(position) || translation.NeedsFrames(position));
        if (!running || !IsVisible || (!softwareActive && transitionDuration == 0))
        {
            StopFallbackClock();
            return;
        }
        if (renderClock.IsEnabled) return;
        if (!current.UsesComposition && OperatingSystem.IsWindows()) raisedTimerResolution = BeginTimerPeriod(1) == 0;
        renderClock.Start();
    }

    private void StopFallbackClock()
    {
        renderClock.Stop();
        if (!raisedTimerResolution) return;
        EndTimerPeriod(1);
        raisedTimerResolution = false;
    }

    internal void SetLyrics(IReadOnlyList<LyricLine> lines, string message)
    {
        StopLineTransition();
        lyrics = lines;
        if (lines.Count != 0) PublishPlaybackClock();
        empty = message;
        renderedLine = -1;
        hasTranslation = lyrics.Any(line => !string.IsNullOrWhiteSpace(line.Translation));
        RefreshTranslationButton();
        RenderLyrics();
    }

    internal void SetLocked(bool locked)
    {
        if (!passthrough.IsSupported || locked == Locked) return;
        Locked = locked;
        if (locked) EndDrag();
        RefreshTranslationButton();
        ApplyWindowInteraction();
        ScheduleSave();
        LockChanged?.Invoke();
        Program.Log("R2_DESKTOP_LYRIC_LOCK", new { locked });
    }

    private void RefreshTranslationButton()
    {
        translationButton.IsVisible = hasTranslation;
        translationButton.Background = (appearance.LocalTranslation ?? showTranslation) ? new SolidColorBrush(DesignTokens.LyricIris, .32) : Brushes.Transparent;
    }

    internal void ApplyAppearance(DesktopLyricOptions value)
    {
        appearance = value;
        PublishPlaybackClock();
        serif = value.Serif;
        labels.Spacing = Math.Clamp(value.LineSpacing, 0, 24);
        UpdatePlate();
        RefreshTranslationButton();
        RefreshWallpaper();
        fontSize = Math.Clamp(value.FontSize, 18, 46);
        UpdateFont();
        renderedLine = -1;
        RenderLyrics();
    }

    private static Color ParseColor(string? value, Color fallback) =>
        value != null && Color.TryParse(value, out var color) ? color : fallback;

    internal void ResetAppearance()
    {
        fontSize = DesktopLyricOptions.DefaultFontSize;
        AdjustFont(0);
        Place(null);
        ScheduleSave();
    }

    private void Place(PixelPoint? requested)
    {
        var saved = requested is { } point ? new PixelPoint(appearance.CenterX ?? point.X, point.Y) : (PixelPoint?)null;
        var screen = (saved is { } location ? Screens.ScreenFromPoint(location) : null)
            ?? reference.Screens.ScreenFromWindow(reference) ?? Screens.Primary;
        if (screen == null) return;
        MeasureForScreen(screen);
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var center = saved is { } target && area.Contains(target)
            ? new PixelPoint(appearance.CenterX ?? target.X + ToPixels(Width / 2, scale), target.Y)
            : new PixelPoint(area.X + area.Width / 2, area.Bottom - ToPixels(Height, scale) - 70);
        SetAnchor(center, screen);
    }

    private void OnScreensChanged(object? sender, EventArgs e) => QueueDisplayReflow();

    private void QueueDisplayReflow()
    {
        if (!placed || reflowPending) return;
        reflowPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            reflowPending = false;
            if (!IsVisible) return;
            if (Screens.All.FirstOrDefault(s => s.WorkingArea.Contains(preferredAnchor)) is { } screen)
            {
                MeasureForScreen(screen);
                Reposition(screen);
            }
            else
            {
                Place(null);
                ScheduleSave();
            }
        }, DispatcherPriority.Loaded);
    }

    private void SetAnchor(PixelPoint center, Screen screen)
    {
        var area = screen.WorkingArea;
        preferredAnchor = new PixelPoint(Math.Clamp(center.X, area.X, area.Right - 1),
            Math.Clamp(center.Y, area.Y, area.Bottom - 1));
        Reposition(screen);
    }

    private static PixelPoint Fit(PixelRect area, PixelPoint center, double scale, double width, double height)
    {
        int right = area.Right - (int)Math.Ceiling(width * scale);
        int bottom = area.Bottom - (int)Math.Ceiling(height * scale);
        return new PixelPoint(Math.Clamp(center.X - ToPixels(width / 2, scale), area.X, Math.Max(area.X, right)),
            Math.Clamp(center.Y, area.Y, Math.Max(area.Y, bottom)));
    }

    private void Reposition(Screen screen)
    {
        var target = Fit(screen.WorkingArea, preferredAnchor, screen.Scaling, Width, Height);
        if (Position != target) Position = target;
        PositionToolbar();
    }

    private void ShowTools(bool shown)
    {
        if (toolbarClosed || (shown && Locked) || toolbarWindow.IsVisible == shown) return;
        if (shown)
        {
            toolbarWindow.Show(this);
            PositionToolbar();
            tools.Opacity = 1;
        }
        else
        {
            tools.Opacity = 0;
            toolbarWindow.Hide();
            SetExtrasVisible(false);
        }
    }

    private void PlaceTip(Button button)
    {
        ToolTip.SetPlacement(button, tipPlacement);
        ToolTip.SetVerticalOffset(button, tipPlacement == PlacementMode.Top ? -8 : 8);
    }

    private void PositionToolbar()
    {
        if (!toolbarWindow.IsVisible || !labels.IsAttachedToVisualTree()) return;
        var anchor = labels.PointToScreen(new Point(labels.Bounds.Width / 2, 0));
        var scale = toolbarWindow.RenderScaling;
        var width = ToPixels(toolbarWindow.ClientSize.Width, scale);
        var height = ToPixels(toolbarWindow.ClientSize.Height, scale);
        var target = new PixelPoint(anchor.X - width / 2, anchor.Y - height);
        if (Screens.ScreenFromPoint(anchor) is { } screen)
        {
            var area = screen.WorkingArea;
            bool below = target.Y < area.Y;
            int y = below ? labels.PointToScreen(new Point(0, labels.Bounds.Height)).Y : target.Y;
            var placement = below ? PlacementMode.Bottom : PlacementMode.Top;
            if (tipPlacement != placement)
            {
                tipPlacement = placement;
                foreach (var button in toolbarButtons) ToolTip.SetPlacement(button, placement);
            }
            // Reserve the same centre at screen edges in both states, even with fractional scaling.
            int full = ToPixels(FullToolbarWidth, scale);
            int center = full > area.Width ? area.X + area.Width / 2 :
                Math.Clamp(anchor.X, area.X + full / 2, area.Right - (full - full / 2));
            target = new PixelPoint(Math.Clamp(center - width / 2, area.X, Math.Max(area.X, area.Right - width)),
                Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - height)));
        }
        if (toolbarWindow.Position != target) toolbarWindow.Position = target;
    }

    private void StartDrag(object? sender, PointerPressedEventArgs args)
    {
        if (sender is not Control surface || Locked || !args.GetCurrentPoint(surface).Properties.IsLeftButtonPressed ||
            args.Source is Visual source && (source is Button || source.FindAncestorOfType<Button>() != null)) return;
        var start = surface.PointToScreen(args.GetPosition(surface));
        grabOffset = new Point((start.X - Position.X) / RenderScaling - Width / 2,
            (start.Y - Position.Y) / RenderScaling);
        dragPointer = args.Pointer;
        expandTools.Stop();
        hideTools.Stop();
        args.Pointer.Capture(surface);
        args.Handled = true;
    }

    private void MoveDrag(object? sender, PointerEventArgs args)
    {
        if (sender is not Control surface || args.Pointer != dragPointer) return;
        if (Locked || !args.GetCurrentPoint(surface).Properties.IsLeftButtonPressed)
        {
            EndDrag();
            return;
        }
        var point = surface.PointToScreen(args.GetPosition(surface));
        var screen = Screens.ScreenFromPoint(point) ?? Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen == null) return;
        if (current.MaxWidth != LineLimit(screen.WorkingArea.Width, screen.Scaling, fontSize))
            MeasureForScreen(screen);
        SetAnchor(new PixelPoint(point.X - ToPixels(grabOffset.X, screen.Scaling),
            point.Y - ToPixels(grabOffset.Y, screen.Scaling)), screen);
        ScheduleSave();
        args.Handled = true;
    }

    private void EndDrag()
    {
        var pointer = dragPointer;
        dragPointer = null;
        pointer?.Capture(null);
        if (pointer != null && (tools.IsPointerOver || layout.IsPointerOver)) EnterToolbarArea();
        else ScheduleToolbarHide();
    }

    private void AdjustFont(double difference)
    {
        fontSize = Math.Clamp(fontSize + difference, 18, 46);
        UpdateFont();
        if (difference != 0) ScheduleSave();
    }

    private void UpdateFont()
    {
        StopLineTransition();
        var family = appearance.FontName is { Length: > 0 } name ? new FontFamily(name) :
            serif ? DesignTokens.LyricSerif : FontFamily;
        current.SetFont(family, fontSize);
        outgoing.SetFont(family, fontSize);
        translation.SetFont(family, Math.Max(14, fontSize * (appearance.Preset == LyricPreset.Bilingual ? .78 : .62)));
        next.SetFont(family, Math.Max(16, fontSize * .63));
        previousLine.SetFont(family, Math.Max(16, fontSize * .63));
        ResizeToLyrics();
    }

    private static int ToPixels(double value, double scale) => (int)Math.Round(value * scale);

    // Work in DIPs. Keep side margins on narrow displays and cap reading distance on ultrawide screens.
    private static double LineLimit(int workPixels, double scale, double font)
    {
        double available = workPixels / scale;
        double budget = Math.Min(available * .80, Math.Max(1080, font * 48));
        return Math.Max(1, Math.Floor(Math.Min(budget, available - 2 * ShadowGutter - 2)));
    }

    private void ResizeToLyrics()
    {
        var screen = (placed ? Screens.ScreenFromPoint(preferredAnchor) : reference.Screens.ScreenFromWindow(reference))
            ?? Screens.Primary;
        if (screen == null) return;
        MeasureForScreen(screen);
        if (placed) Reposition(screen);
    }

    private void MeasureForScreen(Screen screen)
    {
        var limit = LineLimit(screen.WorkingArea.Width, screen.Scaling, fontSize);
        if (current.MaxWidth != limit)
        {
            current.MaxWidth = outgoing.MaxWidth = translation.MaxWidth = previousLine.MaxWidth = next.MaxWidth = limit;
            if (outgoing.HasText) outgoing.Width = outgoing.InkSize.Width;
        }
        labels.InvalidateMeasure();
        labels.Measure(Size.Infinity);
        // DesiredSize includes the shadow margin, once.
        Width = Math.Max(2 * ShadowGutter, Math.Ceiling(labels.DesiredSize.Width));
        Height = Math.Max(2 * ShadowGutter, Math.Ceiling(labels.DesiredSize.Height));
    }

    internal void SetShowTranslation(bool visible)
    {
        StopLineTransition();
        showTranslation = visible;
        RefreshTranslationButton();
        renderedLine = -1;
        RenderLyrics();
    }

    private void ScheduleSave()
    {
        if (!IsVisible) return;
        saveDelay.Stop();
        saveDelay.Start();
    }

    private void CenterOutgoingLine() =>
        Canvas.SetLeft(outgoing, (currentBand.Bounds.Width - outgoing.Width) / 2);

    private static double LineDuration(LyricLine line, LyricLine? following)
    {
        var duration = line.Duration.TotalSeconds;
        if (duration <= 0) duration = following == null ? 3 : (following.Start - line.Start).TotalSeconds;
        return Math.Max(.1, duration);
    }

    private double PlaybackPosition => anchorPosition +
        (running ? Stopwatch.GetElapsedTime(anchorTimestamp).TotalSeconds : 0);

    private void StopLineTransition()
    {
        if (transitionDuration == 0) return;
        transitionDuration = 0;
        outgoing.SetLine(null);
        current.Opacity = translation.Opacity = 1;
        currentShift.Y = outgoingShift.Y = 0;
        if (current.UsesComposition && renderClock.IsEnabled) StopFallbackClock();
    }

    private void BeginLineTransition(int previous, double position, double remaining)
    {
        var oldLine = lyrics[previous];
        var following = lyrics[previous + 1];
        outgoing.SetLine(oldLine.Text, oldLine.Start.TotalSeconds, LineDuration(oldLine, following), oldLine.Words);
        outgoing.SetPosition(position);
        outgoing.Width = outgoing.InkSize.Width;
        CenterOutgoingLine();
        transitionStart = position;
        transitionDuration = Math.Min(.22, remaining * .4);
        UpdateFallbackClock();
    }

    private void SampleTransition(double position)
    {
        if (transitionDuration == 0) return;
        double t = (position - transitionStart) / transitionDuration;
        if (t >= 1 || t < 0 || DesktopPreferences.Behavior.ReduceStageMotion)
        {
            StopLineTransition();
            return;
        }
        double enter = 1 - Math.Pow(1 - t, 3);
        double distance = Math.Min(fontSize * .30, 11);
        outgoingShift.Y = -distance * t;
        currentShift.Y = distance * (1 - enter);
        outgoing.Opacity = Math.Pow(Math.Max(0, 1 - t * 1.8), 2);
        current.Opacity = .15 + .85 * enter;
        translation.Opacity = .55 + .45 * enter;
    }

    private void RenderLyrics()
    {
        if (lyrics.Count == 0)
        {
            StopFallbackClock();
            currentBand.IsVisible = !string.IsNullOrWhiteSpace(empty);
            current.SetLine(empty);
            translation.SetLine(null);
            next.SetLine(null);
            previousLine.SetLine(null);
            ResizeToLyrics();
            return;
        }
        var position = PlaybackPosition;
        int first = 0, end = lyrics.Count;
        while (first < end)
        {
            int middle = first + (end - first) / 2;
            if (lyrics[middle].Start.TotalSeconds <= position) first = middle + 1;
            else end = middle;
        }
        int index = Math.Max(0, first - 1);
        if (index != renderedLine)
        {
            var previous = renderedLine;
            renderedLine = index;
            var line = lyrics[index];
            var following = index + 1 < lyrics.Count ? lyrics[index + 1] : null;
            var duration = LineDuration(line, following);
            currentBand.IsVisible = !string.IsNullOrWhiteSpace(line.Text);
            StopLineTransition();
            double remaining = (following?.Start.TotalSeconds ?? line.Start.TotalSeconds + duration) - position;
            if (running && !skipTransition && previous >= 0 && index == previous + 1 &&
                remaining >= .25 && current.HasText && currentBand.IsVisible && IsVisible &&
                !DesignTokens.ShaderDegrade && !DesktopPreferences.Behavior.ReduceStageMotion && appearance.Preset != LyricPreset.Minimal)
                BeginLineTransition(previous, position, remaining);
            current.SetLine(line.Text, line.Start.TotalSeconds, duration, line.Words);
            translation.SetLine((appearance.LocalTranslation ?? showTranslation) ? line.Translation : null, line.Start.TotalSeconds, duration, line.TranslationWords);
            previousLine.SetLine(appearance.Layout == DesktopLyricLayout.Context && index > 0 ? lyrics[index - 1].Text : null);
            next.SetLine(appearance.Layout == DesktopLyricLayout.SingleLine ? null : following?.Text);
            ResizeToLyrics();
        }
        SampleTransition(position);
        if (!current.UsesComposition) current.SetPosition(position);
        if (!translation.UsesComposition) translation.SetPosition(position);
        if (!current.UsesComposition || transitionDuration > 0) UpdateFallbackClock();
    }
}
