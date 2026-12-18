using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaloniaLyrics;
using CommunityToolkit.Mvvm.Input;
using KugouAvaloniaPlayer.Services;

namespace HuayuanPreview.R2;

public partial class R2ShellView
{
    private CancellationTokenSource? lyricRequest;
    private string? lyricTrack;
    private CoreLyric[]? previousLocalLyrics;
    private bool lyricOpen;
    private DesktopLyricWindow? desktopLyrics;
    internal bool DesktopLyricsVisible => desktopLyrics != null;
    internal event Action<bool>? DesktopLyricsVisibilityChanged;
    private LyricLine[] displayedLyrics = [];
    private string lyricMessage = "";
    private bool closingLyricsForExit;
    private Task lyricPreferencesWrite = Task.CompletedTask;

    private void InitializeLyricOverlay()
    {
        FullLyricView.SeekCommand = new RelayCommand<TimeSpan>(position =>
        {
            if (model != null)
            {
                Program.Log("R2_LYRIC_LINE_SEEK", new { seconds = position.TotalSeconds });
                _ = model.Player.Seek(Math.Max(0,position.TotalSeconds-lyricOffset));
            }
        });
        InstallLyricsMenu();
        InstallDesktopLyricsMenu(DesktopLyricToggle);
        InstallDesktopLyricsMenu(FullDesktopLyricToggle);
        UpdateDesktopLyricButtons();
        DetachedFromVisualTree += (_, _) =>
        {
            CloseLyricOverlay();
            if (desktopLyrics != null) desktopLyrics.Close();
            ReleaseLyricsIfHidden();
        };
    }

    private void ToggleLyricOverlay()
    {
        if (lyricOpen) { CloseLyricOverlay(); return; }
        lyricOpen = true;
        ++sleeveGeneration;
        MainDock.Opacity = 0;
        MainDock.IsHitTestVisible = false;
        MainDock.IsEnabled = false;
        LyricControls.Transitions = null;
        LyricControls.Opacity = reduceMotion ? 1 : 0;
        LyricSleeve.LayoutUpdated += BeginSleeveFlight;
        LyricsOverlay.IsVisible = true;
        LyricsOverlay.Opacity = 0;
        SetFadeDirection(LyricsOverlay, entering: true);
        StartStage();
        FullLyricView.IsActive = true;
        CancelSuggestions();
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (lyricOpen) LyricsOverlay.Opacity = 1;
        }, Avalonia.Threading.DispatcherPriority.Render);
        UpdateVolume();
        UpdateProgress();
    }

    private void HideLyricOverlay(object? sender, RoutedEventArgs args) => CloseLyricOverlay();
    private void CloseLyricOverlay()
    {
        if (!lyricOpen) return;
        lyricOpen = false;
        model?.Workspace?.FollowPlayback();
        StopStage();
        var closing = ++sleeveGeneration;
        LyricSleeve.LayoutUpdated -= BeginSleeveFlight;
        LyricControls.Transitions = null;
        LyricControls.Opacity = 0;
        if (!reduceMotion) LyricSleeve.RenderTransform = FoldedSleeve();
        CancelComments();
        ReleaseLyricsIfHidden();
        SetFadeDirection(LyricsOverlay, entering: false);
        LyricsOverlay.Opacity = 0;
        Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            if (!lyricOpen && closing == sleeveGeneration)
            {
                FullLyricView.IsActive = false;
                LyricsOverlay.IsVisible = false;
                MainDock.Opacity = 1;
                MainDock.IsEnabled = true;
                MainDock.IsHitTestVisible = true;
            }
        }, DesignTokens.MotionEffectsSlow.Duration);
    }

    private void UpdateFullLyricClock()
    {
        if (!lyricOpen || model?.Player is not { } player) return;
        if(offsetEntry!=player.State.CurrentEntryId){offsetEntry=player.State.CurrentEntryId;lyricOffset=0;}
        FullLyricView.Position = TimeSpan.FromSeconds(Math.Max(0, player.State.Position+lyricOffset));
        FullLyricView.IsPositionClockRunning = player.State.Playing;
    }

    private void UpdateLyricOverlay()
    {
        if ((!lyricOpen && desktopLyrics == null) || model == null) return;
        var player = model.Player;
        var row = player.DisplayedPlayingSong;
        if (lyricOpen) UpdateCommentTrack(row);
        UpdateFullLyricClock();
        if (row == null)
        {
            if (lyricTrack != null || lyricMessage.Length == 0)
                SetLyrics([], "播放一首歌曲后查看歌词");
            lyricRequest?.Cancel();
            otherLyricRequest?.Cancel();
            activeLyricOverride = null;
            lyricTrack = null;
            return;
        }
        if (row.Track.Key == lyricTrack && (activeLyricOverride == lyricTrack ||
            row.IsProviderTrack || ReferenceEquals(previousLocalLyrics, player.State.Lyrics))) return;
        if (row.Track.Key != lyricTrack)
        {
            activeLyricOverride = null;
            otherLyricRequest?.Cancel();
        }
        lyricTrack = row.Track.Key;
        lyricRequest?.Cancel();
        previousLocalLyrics = row.IsProviderTrack ? null : player.State.Lyrics;
        SetLyrics([], "正在加载歌词…");
        _ = LoadTrackLyricsAsync(row, previousLocalLyrics);
    }

    private async Task LoadTrackLyricsAsync(TrackRow track, CoreLyric[]? local)
    {
        if (model == null) return;
        var key = track.Track.Key;
        using var request = new CancellationTokenSource();
        lyricRequest = request;
        try
        {
            LyricLine[] saved = [];
            try { saved = await Task.Run(() => LyricOverride.Read(key)?.Parse() ?? [], request.Token); }
            catch (Exception error) when (error is not OperationCanceledException)
            { Program.Log("R23_LYRIC_OVERRIDE_READ_FAILED", new { type = error.GetType().Name }); }
            if ((!lyricOpen && desktopLyrics == null) || lyricTrack != key || request.IsCancellationRequested) return;
            if (saved.Length > 0)
            {
                activeLyricOverride = key;
                SetLyrics(saved, "");
                Program.Log("R23_LYRIC_OVERRIDE_RESTORED", new { lines = saved.Length });
                return;
            }
            if (!track.IsProviderTrack)
            {
                SetLyrics((local ?? []).Select(line => line.RenderLine).ToArray(), "未找到本地歌词");
                return;
            }
            var id = key[(key.LastIndexOf(':') + 1)..];
            if (track.IsQqTrack || track.IsNeteaseTrack && long.TryParse(id, out _))
            {
                var lyric = track.IsQqTrack
                    ? await model.Adapter.GetQq().LyricsAsync(id, request.Token)
                    : await model.Adapter.GetNetease().LyricsAsync(track.NeteaseId, request.Token);
                var synchronized = await Task.Run(() =>
                {
                    var original = LyricsService.ParseDesktopRenderLines(lyric.Original, "lrc");
                    return MergeTranslations(original, LyricsService.ParseDesktopRenderLines(lyric.Translation, "lrc"));
                }, request.Token);
                if ((lyricOpen || desktopLyrics != null) && lyricTrack == key && !request.IsCancellationRequested)
                {
                    SetLyrics(synchronized, "这首歌暂无歌词");
                    if (track.IsQqTrack)
                        Program.Log("QQ_LYRIC", new { lines = synchronized.Length, translations = synchronized.Count(line => line.Translation != null) });
                }
                return;
            }
            var result = await model.Concept.DesktopCall((gateway, ct) => gateway.ReadDesktopLyricAsync(id, ct), request.Token);
            var lines = result == null ? [] : await Task.Run(() => LyricsService.ParseDesktopRenderLines(result.Text, result.Format), request.Token);
            if ((!lyricOpen && desktopLyrics == null) || lyricTrack != key || request.IsCancellationRequested) return;
            SetLyrics(lines, "这首歌暂无歌词");
            Program.Log("R2_DESKTOP_LYRICS", new { lines = lines.Length, wordLines = lines.Count(line => line.Words.Count > 0), translations = lines.Count(line => !string.IsNullOrWhiteSpace(line.Translation)) });
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested && (lyricOpen || desktopLyrics != null) && key == lyricTrack)
                SetLyrics([], "歌词暂时无法加载");
            Program.Log(track.IsQqTrack ? "QQ_LYRIC_FAILED" : "R2_DESKTOP_LYRICS_FAILED", new { type = error.GetType().Name });
        }
        finally
        {
            if (ReferenceEquals(lyricRequest, request)) lyricRequest = null;
        }
    }

    internal static LyricLine[] MergeTranslations(LyricLine[] original, LyricLine[] translated)
    {
        var byStart = translated.Where(line => !string.IsNullOrWhiteSpace(line.Text))
            .GroupBy(line => line.Start).ToDictionary(group => group.Key, group => group.First());
        return original.Select(line => byStart.TryGetValue(line.Start, out var translation)
            ? new LyricLine
            {
                Text = line.Text, Start = line.Start, Duration = line.Duration, Words = line.Words,
                Romanization = line.Romanization, Translation = translation.Text, TranslationWords = translation.Words
            } : line).ToArray();
    }

    private void SetLyrics(LyricLine[] lines, string empty)
    {
        // The same timed lines feed both renderers. A line without word timing is a single sweep.
        lines = lines.Select((line, index) =>
        {
            if (line.Words.Count > 0 || string.IsNullOrWhiteSpace(line.Text)) return line;
            var duration = line.Duration > TimeSpan.Zero ? line.Duration :
                index + 1 < lines.Length ? lines[index + 1].Start - line.Start : TimeSpan.FromSeconds(3);
            if (duration <= TimeSpan.Zero) duration = TimeSpan.FromSeconds(3);
            return new LyricLine
            {
                Start = line.Start, Duration = duration, Text = line.Text, Translation = line.Translation,
                Romanization = line.Romanization, TranslationWords = line.TranslationWords,
                Words = [new LyricWord { Start = line.Start, Duration = duration, Text = line.Text }]
            };
        }).ToArray();
        displayedLyrics = lines;
        lyricMessage = empty;
        FullLyricView.Lines = lines;
        LyricEmpty.Text = empty;
        QuietVerse.IsVisible = lines.Length == 0;
        if (lines.Length == 0 && string.IsNullOrWhiteSpace(empty)) LyricEmpty.Text = "静听音乐";
        TranslationToggle.IsEnabled = lines.Any(line => !string.IsNullOrWhiteSpace(line.Translation));
        ToolTip.SetTip(TranslationToggle, TranslationToggle.IsEnabled ? "显示或隐藏译文" : "当前曲目暂无译文");
        FullLyricView.ShowTranslation = showTranslation && TranslationToggle.IsEnabled;
        desktopLyrics?.SetLyrics(lines, empty);
    }

    private void ReleaseLyricsIfHidden()
    {
        if (lyricOpen || desktopLyrics != null) return;
        lyricRequest?.Cancel();
        otherLyricRequest?.Cancel();
        lyricRequest = null;
        lyricTrack = null;
        activeLyricOverride = null;
        previousLocalLyrics = null;
        displayedLyrics = [];
        lyricMessage = "";
    }

    private void ToggleDesktopLyrics(object? sender, RoutedEventArgs args)
        => ToggleDesktopLyricsFromHost();

    internal void ToggleDesktopLyricsFromHost()
    {
        CancelSuggestions();
        if (desktopLyrics != null) desktopLyrics.Close();
        else OpenDesktopLyrics();
    }

    internal void UnlockDesktopLyricsFromHost() => desktopLyrics?.SetLocked(false);

    internal void ResetDesktopLyricsFromHost()
    {
        if(desktopLyrics!=null)desktopLyrics.ResetAppearance();
        else QueueLyricPreferences(DesktopPreferences.DesktopLyrics with { X = null, Y = null, CenterX = null, FontSize = DesktopLyricOptions.DefaultFontSize });
    }

    private void OpenDesktopLyrics()
    {
        if (desktopLyrics != null || model == null || Window is not { } owner) return;
        var lyrics = new DesktopLyricWindow(owner, model.Player, DesktopPreferences.DesktopLyrics,
            showTranslation, () => _ = SetTranslationAsync(!showTranslation));
        desktopLyrics = lyrics;
        lyrics.PreferencesChanged += QueueLyricPreferences;
        lyrics.Closing += (_, _) => QueueLyricPreferences(lyrics.Capture(closingLyricsForExit));
        lyrics.Closed += (_, _) =>
        {
            desktopLyrics = null;
            DesktopLyricsVisibilityChanged?.Invoke(false);
            UpdateDesktopLyricButtons();
            ReleaseLyricsIfHidden();
        };
        lyrics.Show();
        lyrics.LockChanged += () =>
        {
            UpdateDesktopLyricButtons();
            if (lyrics.Locked) ShowToast("已锁定并穿透，右键播放栏的桌面歌词按钮可解锁");
        };
        DesktopLyricsVisibilityChanged?.Invoke(true);
        if (lyricMessage.Length > 0) lyrics.SetLyrics(displayedLyrics, lyricMessage);
        UpdateDesktopLyricButtons();
        UpdateLyricOverlay();
        lyrics.Sync(model.Player.State);
    }

    internal void RestoreDesktopLyrics()
    {
        if (DesktopPreferences.DesktopLyrics.Visible) OpenDesktopLyrics();
    }

    internal Task CloseDesktopLyricsForExitAsync()
    {
        closingLyricsForExit = true;
        desktopLyrics?.Close();
        return lyricPreferencesWrite;
    }

    private void QueueLyricPreferences(DesktopLyricOptions options)
    {
        lyricPreferencesWrite = SaveAsync(lyricPreferencesWrite, options);
        async Task SaveAsync(Task previous, DesktopLyricOptions options)
        {
            await previous;
            await RunPreferenceActionAsync("desktop_lyrics", () => DesktopPreferences.SetDesktopLyricsAsync(options));
        }
    }

    private void UpdateDesktopLyricButtons()
    {
        foreach (var button in new[] { DesktopLyricToggle, FullDesktopLyricToggle })
        {
            button.Classes.Set("selected", desktopLyrics != null);
            ToolTip.SetTip(button, desktopLyrics == null ? "开启桌面歌词" : "关闭桌面歌词 · 右键解锁或重置");
        }
    }
}
