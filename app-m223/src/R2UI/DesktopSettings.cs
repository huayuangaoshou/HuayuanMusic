using Avalonia.Platform.Storage;
using Avalonia;
using Avalonia.Controls;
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
        var body = new StackPanel { MaxWidth = 1080, HorizontalAlignment = HorizontalAlignment.Stretch, Spacing = 13, Margin = new Thickness(5) };
        var stats = new TextBlock { Classes = { "muted" }, Text = "正在统计缓存…" };
        var devices = new ComboBox { MinWidth = 230, MaxWidth = 400 };
        var labels = Array.Empty<AudioOutputDevice>();
        var clearing = false;
        void Section(string title, params Control[] fields)
        {
            var panel = new StackPanel { Spacing = 9 };
            panel.Children.Add(new TextBlock { Text = title, Classes = { "section-title" }, FontWeight = FontWeight.SemiBold });
            foreach (var field in fields) panel.Children.Add(field);
            body.Children.Add(new Border { Classes = { "collection" }, Padding = new Thickness(20,16), Child = panel });
        }
        static Control Row(string title, Control input)
        {
            var label = new TextBlock { Text=title, VerticalAlignment=VerticalAlignment.Center };
            var group = new Grid { ColumnDefinitions = new ColumnDefinitions("160,*"), ColumnSpacing=10 };
            Grid.SetColumn(input,1);
            group.Children.Add(label); group.Children.Add(input);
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
        Section("外观与个性化",
            Row("外观切换",Choice(["手动","跟随系统","跟随时间"],behavior.AppearanceMode,(p,i)=>p with { AppearanceMode=i })),
            Row("手动配色",Choice(PaletteNames,behavior.Palette,(p,i)=>p with { Palette=i, Dark=i==7 || (i is >0 and <6 && p.Dark) })),
            Row("动画强度",Choice(["关闭主要动效","轻柔","舒展"],behavior.MotionLevel,(p,i)=>p with {MotionLevel=i})),
            Row("玻璃模糊",Choice(["清晰","柔和","朦胧"],behavior.BlurLevel,(p,i)=>p with {BlurLevel=i})),
            Row("玻璃效果",Choice(["弱","标准","强"],behavior.GlassLevel,(p,i)=>p with { GlassLevel=i })),
            Check("跟随封面颜色",behavior.CoverColor,(v,p)=>p with {CoverColor=v},RefreshAppearance),
            Check("启动时直接进入曲库",behavior.StartLibrary,(v,p)=>p with {StartLibrary=v}));
        Section("沉浸歌词",
            Row("歌词字号",Choice(sizes,behavior.LyricScale,(p,i)=>p with {LyricScale=i})),
            Row("译文字号",Choice(sizes,behavior.TranslationScale,(p,i)=>p with {TranslationScale=i})),
            Row("行间距",Choice(["紧凑","标准","宽松"],behavior.LyricSpace,(p,i)=>p with {LyricSpace=i})),
            Check("减少歌词动效",behavior.ReduceStageMotion,(v,p)=>p with {ReduceStageMotion=v},RefreshAppearance));
        Section("常规与窗口",
            Check("启动后恢复上次队列，保持就绪", behavior.RestoreQueue,(value,current)=>current with {RestoreQueue=value}),
            Check("自动监视音乐文件夹变化", behavior.WatchMusicFolders,
                (value, current) => current with { WatchMusicFolders = value },
                () => model?.FolderWatch?.SetEnabledAsync(DesktopPreferences.Behavior.WatchMusicFolders) ?? Task.CompletedTask));
        var quality=Options(["标准","高品 MP3","无损 FLAC"],QualityChoice.SelectedIndex);
        quality.SelectionChanged += (_,_) => QualityChoice.SelectedIndex=quality.SelectedIndex;
        var fade=Check("暂停、恢复与切歌微淡入淡出",behavior.MicroFade,(value,current)=>
        { return current with {MicroFade=value}; });
        fade.IsCheckedChanged+=(_,_)=> SimpleAudioPlayer.DesktopMicroFade=fade.IsChecked==true;
        Section("音频与播放",Row("默认音质",quality), Row("音频输出设备",devices),fade,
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
        var appearance = DesktopPreferences.DesktopLyrics;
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
            if (layoutChoice.SelectedIndex >= 0)
                ApplyLyricAppearance(CurrentAppearance() with { Layout = (DesktopLyricLayout)layoutChoice.SelectedIndex });
        };
        var pure = new CheckBox { Content = "纯净模式（透明、穿透）", IsChecked = appearance.PureMode };
        pure.IsCheckedChanged += (_, _) =>
        {
            var options = CurrentAppearance();
            var enabled = pure.IsChecked == true;
            ApplyLyricAppearance(options with { PureMode = enabled, Locked = enabled || options.Locked });
        };
        Control Numeric(double value, decimal min, decimal max, decimal step,
            Func<DesktopLyricOptions, double, DesktopLyricOptions> update)
        {
            var input = new NumericUpDown { Minimum = min, Maximum = max, Increment = step,
                Value = (decimal)value, Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
            input.ValueChanged += (_, _) =>
            {
                if (input.Value is decimal selected) ApplyLyricAppearance(update(CurrentAppearance(), (double)selected));
            };
            return input;
        }
        Control ColorInput(string? saved, Func<DesktopLyricOptions, string?, DesktopLyricOptions> update)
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
        Section("歌词设置", Row("桌面歌词字体", lyricFont), Row("系统字体覆盖", fontChoice), Row("显示模式", layoutChoice),
            Row("底色模式", lyricBackground), pure,
            Row("主歌词字号", Numeric(appearance.FontSize, 18, 46, 1, (o, v) => o with { FontSize = v })),
            Row("行距", Numeric(appearance.LineSpacing, 0, 24, 1, (o, v) => o with { LineSpacing = v })),
            Row("主歌词颜色", ColorInput(appearance.TextColor, (o, v) => o with { TextColor = v })),
            Row("发光颜色", ColorInput(appearance.GlowColor, (o, v) => o with { GlowColor = v })),
            Row("发光强度", Numeric(appearance.GlowOpacity, 0, 1, .05m, (o, v) => o with { GlowOpacity = v })));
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
        Section("歌曲下载", downloadPath, new WrapPanel { ItemSpacing = 7, LineSpacing = 7, Children =
            { changeDownloadPath, ButtonFor("打开下载目录", OpenDownloadFolder) } });
        var clear=new Button { Classes={"glass-pill"},Content="一键清理缓存" };
        clear.Click += async (_,_) => await RefreshCacheAsync(true);
        Section("缓存与存储", stats, new WrapPanel { ItemSpacing=7, LineSpacing=7, Children={
            ButtonFor("打开缓存目录",OpenCacheFolder),clear } });

        var version = new TextBlock { Text = DesktopBuildIdentity.AboutText,
            Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center };
        var checkUpdate = new Button { Content = "检查更新", Classes = { "glass-pill" } };
        checkUpdate.Click += CheckForUpdates;
        Section("关于与更新", Row("版本", version),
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
        return new ScrollViewer { Content=body, HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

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
