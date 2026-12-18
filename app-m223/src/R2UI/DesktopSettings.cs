using Avalonia.Platform.Storage;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Automation;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using KugouAvaloniaPlayer.Services;
using SimpleAudio;

namespace HuayuanPreview.R2;

public partial class R2ShellView
{
    private R2Page? settingsPage;
    private Task behaviorPreferenceWrite = Task.CompletedTask;
    private static readonly string[] CacheDirectories = ["kugou-artwork-cache", "media-session-artwork"];

    private Task PersistPreferenceAsync(Func<DesktopOptions, DesktopOptions> change, string setting = "behavior")
    {
        return behaviorPreferenceWrite = SaveAsync(behaviorPreferenceWrite);

        async Task SaveAsync(Task previous)
        {
            await previous;
            await RunPreferenceActionAsync(setting, () => DesktopPreferences.SetBehaviorAsync(change));
        }
    }

    private async Task RunPreferenceActionAsync(string setting, Func<Task> action)
    {
        try { await action(); }
        catch (Exception error)
        {
            Program.Log("DESKTOP_PREFERENCE_FAILED", new { setting, type = error.GetType().Name });
            ShowToast("设置暂未保存");
        }
    }

    private void OpenSettings(object? sender, RoutedEventArgs args)
    {
        if (model == null) return;
        settingsPage = new R2Page("设置", BuildSettings());
        model.Workspace.Navigate(settingsPage);
    }

    private Control BuildSettings()
    {
        var behavior = DesktopPreferences.Behavior;
        var body = new StackPanel { Spacing = 14, Margin = new Thickness(4, 2, 12, 16) };
        var indexBar = new UniformGrid { Columns = 4 };
        var sections = new List<(Button Link, Border Card, UniformGrid? Fields)>();
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var page = new Grid { MaxWidth = 1220, RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 10 };
        page.Children.Add(new Border { Classes = { "glass" }, Padding = new Thickness(4), Child = indexBar });
        Grid.SetRow(scroll, 1);
        page.Children.Add(scroll);

        void Mark(Button selected)
        {
            foreach (var section in sections)
                section.Link.Classes.Set("selected", section.Link == selected);
        }

        // At the bottom several short sections may share one scroll position.
        // Keep the clicked label selected until the user scrolls away.
        double? requestedOffset = null;
        (Border Card, double Fraction)? reflow = null;
        void Jump(double target)
        {
            var y = Math.Clamp(target, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
            requestedOffset = y;
            scroll.Offset = new Vector(0, y);
        }
        scroll.ScrollChanged += (_, args) =>
        {
            if (reflow is { } anchor && args.ExtentDelta.Y != 0)
            {
                reflow = null;
                Jump(anchor.Card.Bounds.Y + anchor.Fraction * anchor.Card.Bounds.Height);
                return;
            }
            if (sections.Count == 0 || args.OffsetDelta.Y == 0) return;
            var y = scroll.Offset.Y;
            if (requestedOffset is { } requested && Math.Abs(y - requested) < 2) return;
            requestedOffset = null;
            var active = sections[0].Link;
            foreach (var section in sections)
                if (section.Card.Bounds.Y <= y + 8) active = section.Link;
            Mark(y + scroll.Viewport.Height >= scroll.Extent.Height - 1 ? sections[^1].Link : active);
        };
        page.SizeChanged += (_, _) =>
        {
            indexBar.Columns = page.Bounds.Width >= 900 ? 8 : 4;
            var columns = page.Bounds.Width >= 960 ? 2 : 1;
            if (sections[0].Fields?.Columns == columns) return;
            // Re-anchor after the new row heights have been measured.
            foreach (var section in sections)
            {
                var bounds = section.Card.Bounds;
                if (section.Link.Classes.Contains("selected") && bounds.Height > 0 && scroll.Offset.Y > 0)
                    reflow = (section.Card, Math.Clamp((scroll.Offset.Y - bounds.Y) / bounds.Height, 0, 1));
                if (section.Fields != null) section.Fields.Columns = columns;
            }
        };
        var stats = new TextBlock { Classes = { "muted" }, Text = "正在统计缓存…" };
        var devices = new ComboBox { MinWidth = 230, MaxWidth = 400 };
        var labels = Array.Empty<AudioOutputDevice>();
        var clearing = false;
        void Section(string title, string linkText, string hint, bool pair, params Control[] fields)
        {
            var panel = new StackPanel { Spacing = 10 };
            var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
            heading.Children.Add(new Border { Classes = { "panel-accent" } });
            heading.Children.Add(new TextBlock { Text = title, Classes = { "section-title" }, FontWeight = FontWeight.SemiBold });
            panel.Children.Add(heading);
            if (hint.Length > 0)
                panel.Children.Add(new TextBlock { Text = hint, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
            var cells = pair ? new UniformGrid { Columns = 1 } : null;
            if (cells != null) panel.Children.Add(cells);
            foreach (var field in fields)
            {
                if (cells == null) panel.Children.Add(field);
                else cells.Children.Add(new Border { Padding = new Thickness(0, 5, 14, 5), Child = field });
            }
            var card = new Border { Classes = { "glass", "settings-section" }, Padding = new Thickness(20, 16), Child = panel };
            body.Children.Add(card);
            var link = new Button { Content = linkText, Classes = { "settings-link" } };
            AutomationProperties.SetName(link, "跳转到" + title);
            link.Click += (_, _) =>
            {
                reflow = null;
                Jump(card.Bounds.Y);
                Mark(link);
            };
            indexBar.Children.Add(link);
            sections.Add((link, card, cells));
            if (sections.Count == 1) Mark(link);
        }
        static Control Row(string title, Control input)
        {
            var label = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var group = new Grid { ColumnDefinitions = new ColumnDefinitions("118,*"), ColumnSpacing = 10 };
            AutomationProperties.SetName(input, title);
            if (input is ComboBox combo)
            {
                combo.HorizontalAlignment = HorizontalAlignment.Stretch;
                combo.MaxWidth = Math.Min(combo.MaxWidth, 320);
            }
            Grid.SetColumn(input, 1);
            group.Children.Add(label);
            group.Children.Add(input);
            return group;
        }
        static Button ButtonFor(string label, Action callback)
        {
            var button = new Button { Classes = { "glass-pill" }, Content = label };
            button.Click += (_, _) => callback();
            return button;
        }
        static ComboBox Options(string[] choices,int selected) => new()
        { ItemsSource=choices,SelectedIndex=selected,MinWidth=145,HorizontalAlignment=HorizontalAlignment.Left };
        ToggleSwitch Check(string label,bool value,Func<bool,DesktopOptions,DesktopOptions> update, Func<Task>? afterSave = null)
        {
            var check = new ToggleSwitch { OnContent=label,OffContent=label,IsChecked=value };
            check.IsCheckedChanged += (_, _) =>
            {
                var selected = check.IsChecked == true;
                _ = RunPreferenceActionAsync(label, async () =>
                {
                    await PersistPreferenceAsync(current => update(selected, current), label);
                    if (afterSave != null) await afterSave();
                });
            };
            return check;
        }
        ComboBox Choice(string[] labels, int selected, Func<DesktopOptions,int,DesktopOptions> update)
        {
            var box = Options(labels, Math.Clamp(selected,0,labels.Length-1));
            box.SelectionChanged += async (_,_) =>
            {
                int index = box.SelectedIndex;
                if(index<0)return;
                await PersistPreferenceAsync(p => update(p,index));
                var saved = DesktopPreferences.Behavior;
                if (saved.AppearanceMode == 0 && Window is { } owner)
                    owner.RequestedThemeVariant = saved.Dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
                ApplyPalette(saved);
                FitLyricStage();
            };
            return box;
        }
        Task RefreshAppearance() { ApplyPalette(DesktopPreferences.Behavior); return Task.CompletedTask; }
        string[] sizes = ["小","标准","大","特大"];
        Section("外观与个性化", "外观", "手动配色在外观切换设为“手动”时生效。", true,
            Row("外观切换",Choice(["手动","跟随系统","跟随时间"],behavior.AppearanceMode,(p,i)=>p with { AppearanceMode=i })),
            Row("手动配色",Choice(PaletteNames,behavior.Palette,(p,i)=>p with { Palette=i, Dark=i==7 || (i is >0 and <6 && p.Dark) })),
            Row("动画强度",Choice(["关闭主要动效","轻柔","舒展"],behavior.MotionLevel,(p,i)=>p with {MotionLevel=i})),
            Row("玻璃模糊",Choice(["清晰","柔和","朦胧"],behavior.BlurLevel,(p,i)=>p with {BlurLevel=i})),
            Row("玻璃效果",Choice(["弱","标准","强"],behavior.GlassLevel,(p,i)=>p with { GlassLevel=i })),
            Check("跟随封面颜色",behavior.CoverColor,(v,p)=>p with {CoverColor=v},RefreshAppearance),
            Check("启动时直接进入曲库",behavior.StartLibrary,(v,p)=>p with {StartLibrary=v}));
        Section("沉浸歌词", "沉浸歌词", "分别调整原文和译文的大小，行间距对两者都生效。", true,
            Row("歌词字号",Choice(sizes,behavior.LyricScale,(p,i)=>p with {LyricScale=i})),
            Row("译文字号",Choice(sizes,behavior.TranslationScale,(p,i)=>p with {TranslationScale=i})),
            Row("行间距",Choice(["紧凑","标准","宽松"],behavior.LyricSpace,(p,i)=>p with {LyricSpace=i})),
            Check("减少歌词动效",behavior.ReduceStageMotion,(v,p)=>p with {ReduceStageMotion=v},RefreshAppearance));
        Section("常规与窗口", "常规", "", true,
            Check("启动后恢复上次队列，保持就绪", behavior.RestoreQueue,(value,current)=>current with {RestoreQueue=value}),
            Check("自动监视音乐文件夹变化", behavior.WatchMusicFolders,
                (value, current) => current with { WatchMusicFolders = value },
                () => model?.FolderWatch?.SetEnabledAsync(DesktopPreferences.Behavior.WatchMusicFolders) ?? Task.CompletedTask));
        var quality=Options(["标准","高品 MP3","无损 FLAC"],QualityChoice.SelectedIndex);
        quality.SelectionChanged += (_,_) => QualityChoice.SelectedIndex=quality.SelectedIndex;
        var fade=Check("暂停、恢复与切歌微淡入淡出",behavior.MicroFade,(value,current)=>
        { return current with {MicroFade=value}; });
        fade.IsCheckedChanged+=(_,_)=> SimpleAudioPlayer.DesktopMicroFade=fade.IsChecked==true;
        Section("音频与播放", "播放", "默认音质在下次打开音源时生效。", true,Row("默认音质",quality), Row("音频输出设备",devices),fade,
            Check("切歌时曲间淡入淡出（约 250ms）", behavior.FadeBetweenTracks,
                (value, current) => current with { FadeBetweenTracks = value }));
        var lyricFont = Options(["无衬线（默认）", "文楷（衬线）"], DesktopPreferences.DesktopLyrics.Serif ? 1 : 0);
        var lyricBackground = Options(["透明", "实底"], behavior.LyricBackground == DesktopLyricBackground.Transparent ? 0 : 1);
        lyricBackground.SelectionChanged += async (_, _) =>
        {
            if (lyricBackground.SelectedIndex < 0) return;
            var selected = lyricBackground.SelectedIndex == 0 ? DesktopLyricBackground.Transparent : DesktopLyricBackground.Solid;
            await PersistPreferenceAsync(current => current with { LyricBackground = selected }, "desktop_lyric_background");
            desktopLyrics?.SetBackgroundMode(DesktopPreferences.Behavior.LyricBackground);
        };
        var appearance = desktopLyrics?.Capture(true) ?? DesktopPreferences.DesktopLyrics;
        bool loadingStyle = false;
        DesktopLyricOptions CurrentAppearance() => desktopLyrics?.Capture(true) ?? appearance;
        void ApplyLyricAppearance(DesktopLyricOptions options)
        {
            appearance = options;
            desktopLyrics?.ApplyAppearance(options);
            desktopLyrics?.SetLocked(options.Locked);
            QueueLyricPreferences(desktopLyrics?.Capture(true) ?? options);
        }

        lyricFont.SelectionChanged += (_, _) =>
        {
            if (lyricFont.SelectedIndex >= 0)
                ApplyLyricAppearance(CurrentAppearance() with { Serif = lyricFont.SelectedIndex == 1 });
        };
        var layoutChoice = Options(["单行", "双行", "上下文"], (int)appearance.Layout);
        layoutChoice.SelectionChanged += (_, _) =>
        {
            if (!loadingStyle && layoutChoice.SelectedIndex >= 0)
                ApplyLyricAppearance(CurrentAppearance() with { Layout = (DesktopLyricLayout)layoutChoice.SelectedIndex });
        };
        var pure = new CheckBox { Content = "纯净模式（透明、穿透）", IsChecked = appearance.PureMode };
        pure.IsCheckedChanged += (_, _) =>
        {
            var options = CurrentAppearance();
            var enabled = pure.IsChecked == true;
            ApplyLyricAppearance(options with { PureMode = enabled, Locked = enabled || options.Locked });
        };
        NumericUpDown Numeric(double value, decimal min, decimal max, decimal step,
            Func<DesktopLyricOptions, double, DesktopLyricOptions> update)
        {
            var input = new NumericUpDown { Minimum = min, Maximum = max, Increment = step,
                Value = (decimal)value, Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
            input.ValueChanged += (_, _) =>
            {
                if (!loadingStyle && input.Value is decimal selected) ApplyLyricAppearance(update(CurrentAppearance(), (double)selected));
            };
            return input;
        }
        TextBox ColorInput(string? saved, Func<DesktopLyricOptions, string?, DesktopLyricOptions> update)
        {
            var input = new TextBox { Text = saved, PlaceholderText = "默认", MaxLength = 9, Width = 120,
                HorizontalAlignment = HorizontalAlignment.Left };
            input.LostFocus += (_, _) =>
            {
                var value = input.Text?.Trim();
                if (!string.IsNullOrEmpty(value) && !Color.TryParse(value, out _))
                {
                    ShowToast("请输入有效的颜色，如 #FFFFFF");
                    return;
                }
                ApplyLyricAppearance(update(CurrentAppearance(), value));
            };
            return input;
        }
        var fontNames = new[] { "主题默认" }.Concat(FontManager.Current.SystemFonts.Select(font => font.Name)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(name => name, StringComparer.CurrentCulture)).ToArray();
        var fontChoice = Options(fontNames, Math.Max(0, Array.IndexOf(fontNames, appearance.FontName)));
        fontChoice.SelectionChanged += (_, _) =>
        {
            if (fontChoice.SelectedIndex >= 0)
                ApplyLyricAppearance(CurrentAppearance() with
                    { FontName = fontChoice.SelectedIndex == 0 ? null : fontNames[fontChoice.SelectedIndex] });
        };
        var lyricSize = Numeric(appearance.FontSize, 18, 46, 1, (o, v) => o with { FontSize = v });
        var lineSpace = Numeric(appearance.LineSpacing, 0, 24, 1, (o, v) => o with { LineSpacing = v });
        var ink = ColorInput(appearance.TextColor, (o, v) => o with { TextColor = v });
        var glow = ColorInput(appearance.GlowColor, (o, v) => o with { GlowColor = v });
        var strength = Numeric(appearance.GlowOpacity, 0, 1, .05m, (o, v) => o with { GlowOpacity = v });
        var preset = Options(["自定义", "极简 · 单行", "沉浸 · 双行", "双语 · 原文与译文", "清晰 · 大字"], (int)appearance.Preset);
        var wallpaper = Options(["标准", "浅色壁纸", "深色壁纸", "复杂壁纸", "自动 · 本地壁纸"], (int)appearance.Wallpaper);
        preset.SelectionChanged += (_, _) =>
        {
            if (preset.SelectedIndex < 0) return;
            var chosen = CurrentAppearance().SelectPreset((LyricPreset)preset.SelectedIndex);
            loadingStyle = true;
            try
            {
                layoutChoice.SelectedIndex = (int)chosen.Layout;
                lyricSize.Value = (decimal)chosen.FontSize;
                lineSpace.Value = (decimal)chosen.LineSpacing;
                ink.Text = chosen.TextColor;
                glow.Text = chosen.GlowColor;
                strength.Value = (decimal)chosen.GlowOpacity;
            }
            finally { loadingStyle = false; }
            ApplyLyricAppearance(chosen);
        };
        wallpaper.SelectionChanged += (_, _) =>
        {
            if (wallpaper.SelectedIndex >= 0)
                ApplyLyricAppearance(CurrentAppearance() with { Wallpaper = (WallpaperTone)wallpaper.SelectedIndex });
        };
        Section("桌面歌词", "桌面歌词", "切回自定义可恢复原有样式。自动适配仅在透明模式下分析本机 Windows 壁纸缓存，无法读取时使用标准配色。", true,
            Row("歌词预设", preset), Row("壁纸适配", wallpaper),
            Row("桌面歌词字体", lyricFont), Row("系统字体覆盖", fontChoice), Row("显示模式", layoutChoice),
            Row("底色模式", lyricBackground), pure, Row("主歌词字号", lyricSize), Row("行距", lineSpace),
            Row("主歌词颜色", ink), Row("发光颜色", glow), Row("发光强度", strength));
        var downloadPath = new TextBlock { Text = DesktopPreferences.DownloadFolder,
            Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
        var changeDownloadPath = new Button { Content = "更改下载位置", Classes = { "glass-pill" } };
        changeDownloadPath.Click += (_, _) => _ = RunPreferenceActionAsync("download_folder", async () =>
        {
            if (TopLevel.GetTopLevel(this) is not { } window) return;
            var choices = await window.StorageProvider.OpenFolderPickerAsync(
                new FolderPickerOpenOptions { Title = "选择下载位置" });
            string? folder;
            try { folder = choices.FirstOrDefault()?.TryGetLocalPath(); }
            finally { foreach (var choice in choices) choice.Dispose(); }
            if (folder == null) return;
            await PersistPreferenceAsync(options => options with
            {
                DownloadFolder = folder,
                PreviousDownloadFolders = new[] { DesktopPreferences.DownloadFolderFor(options) }
                    .Concat(options.PreviousDownloadFolders ?? [])
                    .Where(path => !string.Equals(path, folder, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray()
            }, "download_folder");
            downloadPath.Text = DesktopPreferences.DownloadFolder;
        });
        Section("歌曲下载", "下载", "", false, downloadPath, new WrapPanel { ItemSpacing = 7, LineSpacing = 7, Children =
            { changeDownloadPath, ButtonFor("打开下载目录", OpenDownloadFolder) } });
        var clear=new Button { Classes={"glass-pill"},Content="一键清理缓存" };
        clear.Click += async (_,_) => await RefreshCacheAsync(true);
        Section("缓存与存储", "缓存", "", false, stats, new WrapPanel { ItemSpacing=7, LineSpacing=7, Children={
            ButtonFor("打开缓存目录",OpenCacheFolder),clear } });

        var version = new TextBlock { Text = DesktopBuildIdentity.AboutText,
            Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center };
        var checkUpdate = new Button { Content = "检查更新", Classes = { "glass-pill" } };
        checkUpdate.Click += CheckForUpdates;
        Section("快捷键", "快捷键", "点击按键后录入组合键，Delete 清除，Esc 取消。媒体键设置重启后生效。", false, BuildShortcutEditor());
        Section("关于与更新", "关于", "", false, Row("版本", version),
            new WrapPanel { ItemSpacing = 7, LineSpacing = 7, Children = { checkUpdate } });
        body.AttachedToVisualTree += (_, _) => _ = RunPreferenceActionAsync("load_settings", async () =>
        {
            labels = await Task.Run(()=>SimpleAudioPlayer.GetOutputDevices().ToArray());
            devices.ItemsSource = labels.Select(item=>item.Name).ToArray();
            var index=Array.FindIndex(labels,item=>item.DeviceId==SettingsManager.Settings.AudioOutputDeviceId);
            devices.SelectedIndex = index>=0 ? index : 0;
            await RefreshCacheAsync(false);
        });
        devices.SelectionChanged += (_, _) => _ = RunPreferenceActionAsync("audio_output", () =>
        {
            if(devices.SelectedIndex<0||devices.SelectedIndex>=labels.Length||model==null)return Task.CompletedTask;
            var id=labels[devices.SelectedIndex].DeviceId;
            if(id==SettingsManager.Settings.AudioOutputDeviceId)return Task.CompletedTask;
            if(model.Adapter.ChangeDesktopOutput(id))ShowToast("已切换音频输出设备");
            else
            {
                ShowToast("音频设备不可用，保留原设备");
                devices.SelectedIndex=Array.FindIndex(labels,device=>device.DeviceId==SettingsManager.Settings.AudioOutputDeviceId);
            }
            return Task.CompletedTask;
        });
        var refresh = new DispatcherTimer { Interval=TimeSpan.FromSeconds(6) };
        var cacheCensus = new TimerCensus("settingsCacheRefresh", refresh);
        refresh.Tick += async (_,_) =>
        {
            Task work;
            using (cacheCensus.Measure()) work = RefreshCacheAsync(false);
            await work;
        };
        body.AttachedToVisualTree += (_,_) => refresh.Start();
        body.DetachedFromVisualTree += (_,_) => refresh.Stop();
        return page;

        async Task RefreshCacheAsync(bool delete)
        {
            if(clearing)return;
            clearing=true;
            clear.IsEnabled=false;
            try
            {
                if (delete) model?.Adapter.ClearArtworkMemory();
                var report=await Task.Run(()=>MeasureCoverCache(delete));
                stats.Text=$"封面磁盘缓存 {report.Bytes/1048576d:0.##} MiB  ·  音频磁盘缓存 0 B";
                if(delete)ShowToast($"已清理 {report.Removed:N0} 个封面文件，在播音频继续播放");
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException)
            { stats.Text="暂时无法读取缓存目录"; }
            finally { clearing=false;clear.IsEnabled=true; }
        }
    }

    private static (long Bytes,int Removed) MeasureCoverCache(bool delete)
    {
        long bytes=0;
        int removed=0;
        foreach(var subfolder in CacheDirectories)
        {
            var folder=new DirectoryInfo(Path.Combine(AppDataPaths.LocalRoot,subfolder));
            if(!folder.Exists||(folder.Attributes&FileAttributes.ReparsePoint)!=0)continue;
            foreach(var file in folder.EnumerateFiles())
            {
                if((file.Attributes&FileAttributes.ReparsePoint)!=0)continue;
                if(delete)
                {
                    try { file.Delete();removed++;continue; }
                    catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
                }
                if(file.Exists)bytes+=file.Length;
            }
        }
        return (bytes,removed);
    }

    private void OpenCacheFolder()
    {
        try
        {
            var folder=Path.Combine(AppDataPaths.LocalRoot,CacheDirectories[0]);
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder){UseShellExecute=true});
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { ShowToast("暂时无法打开缓存目录"); }
    }
}
