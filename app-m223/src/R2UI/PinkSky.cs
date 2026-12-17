using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace HuayuanPreview.R2;

public partial class R2ShellView
{
    private enum Stage { Album, Text, Cinema }
    private Stage stage;
    private WindowState beforeCinema;
    private bool reduceMotion = DesignTokens.ShaderDegrade || DesktopPreferences.Behavior.ReduceStageMotion || DesktopPreferences.Behavior.MotionLevel == 0;
    private readonly DispatcherTimer idle = new() { Interval = TimeSpan.FromSeconds(3) };
    private static Transitions ResizeMotion() => new()
    {
        new DoubleTransition { Property = WidthProperty, Duration = DesignTokens.MotionEffectsDefault.Duration,
            Easing = DesignTokens.EmphasizedDecelerate }
    };

    private void ToggleNavigation(object? sender, RoutedEventArgs args)
    {
        LibrarySidebar.IsVisible = !LibrarySidebar.IsVisible;
        Root.ColumnDefinitions[0].Width = new GridLength(LibrarySidebar.IsVisible ? 266 : 73);
        ToolTip.SetTip(FoldSidebar, LibrarySidebar.IsVisible ? "折叠侧栏" : "展开侧栏");
    }

    private void InitializePinkSky()
    {
        if (!reduceMotion)
        {
            CurrentFilter.Transitions = ResizeMotion();
        }
        ApplyPalette(DesktopPreferences.Behavior);
        CurrentFilter.GotFocus += (_, _) => ResizeFilter();
        CurrentFilter.LostFocus += (_, _) => ResizeFilter();
        DragArea.SizeChanged += (_, _) => ResizeFilter();
        SizeChanged += (_, _) =>
        {
            // Keep room for long queue counts and the optional comment button.
            VolumePercent.IsVisible = Bounds.Width >= 1190;
            var wide = Bounds.Width >= 1580;
            Grid.SetColumn(QualitySlot, wide ? 1 : 0);
            Grid.SetRow(QualitySlot, wide ? 0 : 1);
            Grid.SetRowSpan(QualitySlot, wide ? 2 : 1);
            Grid.SetRowSpan(DockUtilityButtons, wide ? 2 : 1);
            QualitySlot.Margin = new Thickness(wide ? 12 : 0, 0, 0, 0);
        };
        StageBody.SizeChanged += (_, _) => FitLyricStage();
        LyricControls.SizeChanged += (_, _) => FitLyricStage();
        HookPreview(DesktopProgress);
        HookPreview(FullProgress);
        idle.Tick += (_, _) =>
        {
            idle.Stop();
            if (!lyricOpen || reduceMotion) return;
            if (commentsOpen || queueOpen || StageHeader.IsPointerOver ||
                LyricControls.IsPointerOver || TextTransport.IsPointerOver || VerseTabs.IsPointerOver || FullProgress.IsEditing || FullVolume.IsEditing ||
                FullQuality.IsDropDownOpen)
            {
                // A keyboard dismissal or pointer exit may not generate another move.
                idle.Start();
                return;
            }
            ShowChrome(false);
        };
        LyricsOverlay.AddHandler(PointerMovedEvent, (_, _) => WakeStage(), RoutingStrategies.Tunnel, true);
        LyricsOverlay.AddHandler(PointerPressedEvent, (_, _) => WakeStage(), RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, (_, _) => { if (lyricOpen) WakeStage(); }, RoutingStrategies.Tunnel, true);
        DetachedFromVisualTree += (_, _) => idle.Stop();
    }

    private string? previousDockKey;
    private void AnimateDockCaption()
    {
        var key = model?.Player.DisplayedPlayingSong?.Track.Key;
        if (key == previousDockKey) return;
        previousDockKey = key;
        DockCaption.Transitions = null;
        DockCaption.Opacity = 1;
        DockCaption.RenderTransform = Offset(0, 0);
        if (reduceMotion || !MainDock.IsEffectivelyVisible || !MainDock.IsEnabled) return;
        DockCaption.Opacity = .45;
        DockCaption.RenderTransform = Offset(0, 5);
        var reveal = Spring();
        reveal.Add(new DoubleTransition { Property = OpacityProperty,
            Duration = DesignTokens.MotionEffectsFastDuration, Easing = DesignTokens.EmphasizedDecelerate });
        DockCaption.Transitions = reveal;
        DockCaption.RenderTransform = Offset(0, 0);
        DockCaption.Opacity = 1;
    }

    private void ResizeFilter()
    {
        // Leave a draggable strip even when the account label is at maximum width.
        var available = DragArea.Bounds.Width - Toolbar.ColumnDefinitions[3].ActualWidth - Toolbar.ColumnSpacing;
        if (available <= 0) return;
        var resting = Math.Clamp(available * .62, 264, 384);
        CurrentFilter.MaxWidth = available;
        CurrentFilter.Width = Math.Min(available, resting + (CurrentFilter.IsFocused ? 96 : 0));
    }

    private void HookPreview(CommitSlider slider)
    {
        void Update()
        {
            if (!slider.IsEditing) { SeekHint.IsVisible = false; return; }
            var fraction = slider.Value / Math.Max(1, slider.Maximum);
            if (slider.TranslatePoint(new Point(slider.Bounds.Width * fraction, 0), Root) is not { } p) return;
            var time = TimeSpan.FromSeconds(slider.Value);
            SeekLabel.Text = $"{(int)time.TotalMinutes:00}:{time.Seconds:00}";
            SeekHint.Margin = new Thickness(Math.Clamp(p.X - 30, 0, Math.Max(0, Root.Bounds.Width - 80)), Math.Max(0, p.Y - 32), 0, 0);
            SeekHint.IsVisible = true;
        }
        slider.EditStarted += Update;
        slider.PreviewChanged += Update;
    }

    private void ChangeStage(object? sender, RoutedEventArgs args) =>
        SetStage(sender == CinemaMode ? Stage.Cinema : sender == TextMode ? Stage.Text : Stage.Album);

    private void SetStage(Stage next)
    {
        if (Window is { } window)
        {
            if (next == Stage.Cinema && stage != Stage.Cinema)
            {
                beforeCinema = window.WindowState;
                window.WindowState = WindowState.FullScreen;
            }
            else if (next != Stage.Cinema && stage == Stage.Cinema) window.WindowState = beforeCinema;
        }
        stage = next;
        SyncDrift();
        var textOnly = next == Stage.Text;
        AlbumPanel.IsVisible = !textOnly;
        TextTransport.IsVisible = textOnly;
        StageMaximize.IsVisible = next != Stage.Cinema;
        StageBody.ColumnDefinitions[0].Width = textOnly ? new GridLength(0) : new GridLength(44, GridUnitType.Star);
        StageBody.ColumnSpacing = textOnly ? 0 : 32;
        FitLyricStage();
        FullLyricView.TextAlignment = textOnly ? TextAlignment.Center : TextAlignment.Left;
        AlbumMode.Classes.Set("selected", next == Stage.Album);
        TextMode.Classes.Set("selected", textOnly);
        CinemaMode.Classes.Set("selected", next == Stage.Cinema);
        WakeStage();
    }

    // Use the arranged client area, including after a DPI or window-state change.
    // Keep one artwork instance so resizing never asks a provider for another image.
    private void FitLyricStage()
    {
        var width = StageBody.Bounds.Width;
        var height = StageBody.Bounds.Height;
        if (!lyricOpen || width <= 0 || height <= 0) return;

        var textOnly = stage == Stage.Text;
        // Keep the two columns together on panoramic displays. The backdrop stays full bleed.
        StageBody.MaxWidth = Math.Max(1200, height * 2.24);
        var scale = Math.Min(width / 1200, height / 660);
        var font = textOnly ? Math.Clamp(36 * scale, 32, 88)
            : Math.Clamp((stage == Stage.Cinema ? 33 : 30) * scale, 26, 80);
        FullLyricView.ScrollDuration = TimeSpan.FromMilliseconds(Math.Round(Math.Clamp(276 + 42 * scale, 310, 372)));
        var prefs = DesktopPreferences.Behavior;
        font *= SizeFactor(prefs.LyricScale);
        LyricEmpty.FontSize = Math.Round(Math.Clamp(font * .72, 18, 40));
        FullLyricView.ActiveAnchorRatio = textOnly ? .5 : .46;
        FullLyricView.SecondaryTopSpacing = Math.Round(Math.Clamp(font * .16, 4, 12));
        FullLyricView.LineSpacing = Math.Round(Math.Clamp(font * .33, 8, 24));
        FullLyricView.PrimaryFontSize = Math.Round(font);
        FullLyricView.TranslationFontSize = Math.Round(Math.Max(16, font * .60 * SizeFactor(prefs.TranslationScale)));
        FullLyricView.ItemMargin = new Thickness(0, Math.Round(Math.Max(7, font * .34 * SizeFactor(prefs.LyricSpace))));
        VersePanel.MaxWidth = textOnly ? Math.Min(width, Math.Max(940, font * 28)) : double.PositiveInfinity;
        if (textOnly) return;

        // Keep the two reading areas adjacent on ultrawide screens without limiting
        // the usable canvas when returning to a normal monitor.
        var area = Math.Max(1, width - StageBody.ColumnSpacing);
        var left = Math.Min(area * .445, height * .99);
        StageBody.ColumnDefinitions[0].Width = new GridLength(left);
        var column = left - AlbumPanel.Margin.Left - AlbumPanel.Margin.Right;
        TransportZoom.Height = Math.Round(Math.Clamp(51 * scale, 54, 88));
        // Title wrapping affects the available height. Don't feed the resulting artwork size
        // back into the width of the title, or a long title can force a smaller second layout.
        var panel = Math.Max(1, Math.Min(column, Math.Max(390, height * .76)));
        AlbumPanel.MaxWidth = panel;
        AlbumPanel.Width = panel;
        var reserve = LyricControls.Bounds.Height > 0 ? LyricControls.Bounds.Height : 260;
        var side = Math.Floor(Math.Max(120, Math.Min(panel - 12, Math.Min(height * .70, height - reserve - 22))));
        AlbumArtBox.Width = AlbumArtBox.Height = side;
        LyricSleeve.CornerRadius = new CornerRadius(Math.Round(side / 15) + 1);
        StageTitle.MaxWidth = Math.Max(100, panel - 114);
        StageCredit.MaxWidth = Math.Max(100, panel - 36);
        StageTitle.FontSize = Math.Round(Math.Clamp(22 * scale, 21, 44));
        StageCredit.FontSize = Math.Round(Math.Clamp(15 * scale, 14, 28));
    }

    private async void ChangeMotion(object? sender, RoutedEventArgs args)
    {
        reduceMotion = !reduceMotion;
        UpdateSpectrum();
        StartStage();
        var reduced = reduceMotion;
        await PersistPreferenceAsync(p => p with { ReduceStageMotion = reduced });
    }

    private void StartStage()
    {
        FitLyricStage();
        if (reduceMotion)
        {
            LyricSleeve.Transitions = null;
            LyricSleeve.RenderTransform = Offset(0, 0);
            LyricControls.Opacity = 1;
        }
        MotionChoice.Classes.Set("selected", reduceMotion);
        MotionChoice.IsEnabled = PageMotion;
        FullLyricView.DepthFade = !reduceMotion;
        FullLyricView.EnableScale = !reduceMotion;
        FullLyricView.EnableStagger = !reduceMotion;
        FullLyricView.EnableAnimation = !reduceMotion;
        SyncDrift();
        WakeStage();
    }

    private void StopStage()
    {
        idle.Stop();
        Dawn.Classes.Remove("drift-pink");
        Dusk.Classes.Remove("drift-blue");
        SetStage(Stage.Album);
        ShowChrome(true);
        SeekHint.IsVisible = false;
    }

    private void WakeStage()
    {
        if (!lyricOpen) return;
        ShowChrome(true);
        idle.Stop();
        if (!reduceMotion) idle.Start();
    }

    private void ShowChrome(bool visible)
    {
        if (StageHeader.IsHitTestVisible == visible) return;
        SetVisibility(StageHeader);
        SetVisibility(VerseTabs);
        SetVisibility(StageTransport);
        SetVisibility(TextTransport);
        void SetVisibility(Control control)
        {
            control.Opacity = visible ? 1 : 0;
            control.IsHitTestVisible = visible;
        }
    }
}

// Only the playing row subscribes to frames. Virtualization and pause both stop it.
public sealed class PlayingBars : Control
{
    private static readonly IBrush[] Bands =
    [
        new SolidColorBrush(DesignTokens.AccentStrong), new SolidColorBrush(DesignTokens.BrandIris),
        new SolidColorBrush(DesignTokens.BrandIris), new SolidColorBrush(DesignTokens.BrandBlue)
    ];
    private bool pending;
    private static readonly IBrush[] NightBands =
    [
        new SolidColorBrush(DesignTokens.Petal), new SolidColorBrush(DesignTokens.MistViolet),
        new SolidColorBrush(DesignTokens.MistViolet), new SolidColorBrush(DesignTokens.BlueMid)
    ];
    public static readonly StyledProperty<bool> AnimateBarsProperty =
        AvaloniaProperty.Register<PlayingBars,bool>(nameof(AnimateBars),true);
    public bool AnimateBars { get=>GetValue(AnimateBarsProperty); set=>SetValue(AnimateBarsProperty,value); }
    static PlayingBars() => AffectsRender<PlayingBars>(AnimateBarsProperty);
    public PlayingBars()
    {
        PropertyChanged += (_, change) => { if (change.Property == IsVisibleProperty) InvalidateVisual(); };
    }

    public override void Render(DrawingContext context)
    {
        var time = !AnimateBars || DesignTokens.ShaderDegrade ? 0 : Environment.TickCount64 / 180d;
        for (var i = 0; i < 4; ++i)
        {
            var h = 10 + 6 * Math.Sin(i * 1.7 + time);
            context.DrawRectangle((ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? NightBands : Bands)[i], null,
                new Rect(i * 4.5, 9 - h / 2, 3, h), 1.5, 1.5);
        }
        if (pending || !AnimateBars || DesignTokens.ShaderDegrade || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not { } root) return;
        pending = true;
        root.RequestAnimationFrame(_ =>
        {
            pending = false;
            if (IsEffectivelyVisible) InvalidateVisual();
        });
    }
}

internal sealed class SkySleeve : Control
{
    private readonly uint seed;
    private readonly LinearGradientBrush sky;
    private static readonly Color[] Palette = [Color.Parse("#FFB5D8"),Color.Parse("#A9D7FF"),
        Color.Parse("#C9BBFF"),Color.Parse("#FFAAB6"),Color.Parse("#7999EF"),Color.Parse("#FFC8AA")];

    public SkySleeve(string title, string artist)
    {
        uint key = 17;
        foreach (var c in title + artist) key = unchecked(key * 31 + c);
        seed = key;
        sky = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
            GradientStops = new() { new(Palette[key % 6], 0), new(Palette[(key % 6 + 2) % 6], .85) }
        };
    }

    public override void Render(DrawingContext context)
    {
        double size = Bounds.Width;
        context.FillRectangle(sky, new Rect(Bounds.Size));
        var sun = new Point(size * (.22 + seed % 55 / 100d), size * (.22 + seed % 19 / 100d));
        context.DrawEllipse(new SolidColorBrush(Colors.White, .82), null, sun, size * .12, size * .12);
        for (int i = 0; i < 3; i++)
        {
            var x = ((seed >> (i * 4)) % 17 - 3d) / 10;
            var center = new Point(x * size, (1.07 + i * .15) * size);
            context.DrawEllipse(new SolidColorBrush(Palette[(seed % 6 + i + 1) % 6], .80), null, center, size * .89, size * .62);
        }
    }
}
