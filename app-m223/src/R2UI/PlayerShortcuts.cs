using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using KugouAvaloniaPlayer.Services.GlobalShortcutService;
using ActionId=KugouAvaloniaPlayer.Models.GlobalShortcutAction;

namespace HuayuanPreview.R2;

public partial class R2ShellView
{
    internal DesktopGlobalShortcuts? Shortcuts;
    private readonly HashSet<Key> heldKeys=[];
    private Guid offsetEntry;
    private double lyricOffset;
    private Action<KeyEventArgs>? recording;
    private bool savingKeys;
    private static readonly (string Id,string Label,string Gesture)[] LocalActions=[
        ("PlayPause","播放 / 暂停","Space"),("PreviousTrack","上一首","Ctrl+Left"),("NextTrack","下一首","Ctrl+Right"),
        ("Back5","后退 5 秒","Left"),("Forward5","前进 5 秒","Right"),
        ("Back15","后退 15 秒","Shift+Left"),("Forward15","前进 15 秒","Shift+Right"),
        ("VolumeUp","音量 +5%","Up"),("VolumeDown","音量 −5%","Down"),("Mute","静音","M"),
        ("Favorite","红心","Ctrl+L"),("Search","搜索","Ctrl+K"),("Queue","播放队列","Ctrl+P"),
        ("Undo","撤销队列移除","Ctrl+Z"),("Lyrics","全面歌词","F11"),("ToggleDesktopLyric","桌面歌词","D"),
        ("MiniPlayer","迷你模式","Ctrl+Shift+M"),("Options","设置","Ctrl+OemComma"),
        ("Back","后退","Alt+Left"),("Forward","前进","Alt+Right"),
        ("Translate","歌词翻译","T"),("Roman","歌词音译","R"),
        ("Earlier","歌词提前 0.2 秒","OemOpenBrackets"),("Later","歌词延后 0.2 秒","OemCloseBrackets"),
        ("ResetOffset","歌词对齐复位","Back"),("Larger","放大歌词","OemPlus"),("Smaller","缩小歌词","OemMinus")];

    private static string BindingFor(DesktopOptions o,string id,string fallback) =>
        o.KeyBindings?.TryGetValue(id,out var value)==true ? value : fallback;

    private void WirePlayerKeys()
    {
        AddHandler(KeyUpEvent,(_,e)=>heldKeys.Remove(e.Key),RoutingStrategies.Tunnel,true);
        LostFocus+=(_,_)=>{if(!IsKeyboardFocusWithin)heldKeys.Clear();};
        foreach(var slider in new[]{VolumeSlider,FullVolume})
            slider.AddHandler(PointerWheelChangedEvent,(_,e)=>{
                if(model==null||e.Delta.Y==0)return;
                ChangeVolume(Math.Sign(e.Delta.Y));
                e.Handled=true;
            },RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent,(_,e)=>{
            var p=e.GetCurrentPoint(this).Properties.PointerUpdateKind;
            if(p==PointerUpdateKind.XButton1Pressed)GoBack(null,new());
            else if(p==PointerUpdateKind.XButton2Pressed)GoForward(null,new());
            else return;
            e.Handled=true;
        },RoutingStrategies.Tunnel);
    }

    private void ChangeVolume(int direction)
    {
        if(model!=null)_=model.Player.SetVolume(Math.Clamp(model.Player.State.Volume+direction*0.05,0,1));
    }

    internal bool HandleGlobalKey(ActionId action)
    {
        if(recording!=null||savingKeys)return true;
        if(action==ActionId.ShowMainWindow)return false;
        return RunKey(action.ToString());
    }

    private bool RunKey(string id)
    {
        if(model==null)return false;
        var player=model.Player;
        var command=id switch {
            "PlayPause"=>player.TogglePlayPauseCommand,"PreviousTrack"=>player.PlayPreviousCommand,
            "NextTrack"=>player.PlayNextCommand,"Mute"=>player.MuteCommand,
            "Favorite"=>player.FavoriteCurrentCommand,"Undo"=>player.UndoRemovalCommand,_=>null};
        if(command!=null)
        {
            if(id=="Undo"&&!player.CanUndoRemoval)return false;
            if(command.CanExecute(null))command.Execute(null);
            return true;
        }
        switch(id)
        {
            case "VolumeUp":case "VolumeDown":ChangeVolume(id=="VolumeUp"?1:-1);break;
            case "Forward5":case "Back5":case "Forward15":case "Back15":
                if(player.State.Duration>0)
                    _=player.Seek(Math.Clamp(player.State.Position+(id.StartsWith("Back")?-1:1)*(id.EndsWith("15")?15:5),0,player.State.Duration));
                break;
            case "Queue":SetQueueOpen(!queueOpen);break;
            case "Lyrics":ToggleLyricOverlay();break;
            case "Search":
                if(queueOpen)SetQueueOpen(false);
                if(lyricOpen)CloseLyricOverlay();
                CurrentFilter.Focus();CurrentFilter.SelectAll();break;
            case "ToggleDesktopLyric":ToggleDesktopLyricsFromHost();break;
            case "LockLyrics":if(desktopLyrics!=null)desktopLyrics.SetLocked(!desktopLyrics.Locked);break;
            case "MiniPlayer":if(Window?.IsVisible==true)ToggleMiniMode();break;
            case "Options":OpenSettings(null,new());break;
            case "Back":GoBack(null,new());break;
            case "Forward":GoForward(null,new());break;
            case "Translate" when lyricOpen && TranslationToggle.IsEnabled:_=SetTranslationAsync(!showTranslation);break;
            case "Roman" when lyricOpen:FullLyricView.ShowRomanization=!FullLyricView.ShowRomanization;break;
            case "Earlier" or "Later" or "ResetOffset" when lyricOpen:
                lyricOffset=id=="ResetOffset"?0:Math.Clamp(lyricOffset+(id=="Earlier"?0.2:-0.2),-10,10);
                player.Notify($"歌词偏移 {lyricOffset:+0.0;-0.0;0.0} 秒");break;
            case "Larger" or "Smaller" when lyricOpen:_=AdjustScaleAsync(id=="Larger"?1:-1);break;
            default:return false;
        }
        return true;
    }

    private async Task AdjustScaleAsync(int delta)
    {
        await PersistPreferenceAsync(o=>o with { LyricScale=Math.Clamp(o.LyricScale+delta,0,2) });
        FitLyricStage();
    }

    private readonly Dictionary<string,KeyGesture> parsedKeys=new(StringComparer.OrdinalIgnoreCase);
    private bool MatchesKey(string? text,KeyEventArgs e)
    {
        if(string.IsNullOrWhiteSpace(text))return false;
        try
        {
            if(!parsedKeys.TryGetValue(text,out var gesture))parsedKeys[text]=gesture=KeyGesture.Parse(text);
            return gesture.Matches(e);
        }
        catch(Exception ex) when(ex is FormatException or ArgumentException or InvalidOperationException){return false;}
    }

    private void DispatchLocalKey(KeyEventArgs e)
    {
        var prefs=DesktopPreferences.Behavior;
        if(!prefs.LocalKeys||e.Handled||e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift)return;
        if(e.Source is Visual v)
        {
            if(v is ComboBox || v.FindAncestorOfType<ComboBox>()!=null)return;
            if(e.Key==Key.Space && (v is Button||v.FindAncestorOfType<Button>()!=null))return;
            if(e.Key is Key.Up or Key.Down && (v is ListBox||v.FindAncestorOfType<ListBox>()!=null))return;
        }
        if(e.Key==Key.F2&&e.KeyModifiers==KeyModifiers.None&&model?.Workspace is {Local:true} ws &&
           ws.CurrentPage==ws.DetailPage&&model.Player.State.Lists.Any(l=>l.Id==ws.SelectedPlaylistId&&l.IsCustom))
        {
            _=ws.EditLocalPlaylistAsync(this,ws.SelectedPlaylistId);
            e.Handled=true;
            return;
        }
        if(e.Key==Key.F&&e.KeyModifiers==KeyModifiers.Control){e.Handled=RunKey("Search");return;}
        foreach(var (id,_,fallback) in LocalActions)
        {
            var value=BindingFor(prefs,id,fallback);
            if(!MatchesKey(value,e))continue;
            if(id is not ("VolumeUp" or "VolumeDown" or "Back5" or "Forward5" or "Back15" or "Forward15")&&!heldKeys.Add(e.Key))
            {e.Handled=true;return;}
            e.Handled=RunKey(id);
            return;
        }
    }

    private bool CaptureKey(KeyEventArgs e)
    {
        if(recording==null)return false;
        e.Handled=true;
        if(e.Key is not (Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin))
            recording(e);
        return true;
    }

    private Control BuildShortcutEditor()
    {
        var panel=new StackPanel{Spacing=6};
        var status=new TextBlock{Classes={"muted"}};
        var rows=new WrapPanel();
        var local=new CheckBox{Content="窗口快捷键"};
        var global=new CheckBox{Content="全局快捷键"};
        var media=new CheckBox{Content="系统媒体键"};
        var reset=new Button{Content="恢复默认"};
        panel.Children.Add(new WrapPanel{Children={local,global,media,reset}});
        panel.Children.Add(new TextBlock{Classes={"muted"},TextWrapping=Avalonia.Media.TextWrapping.Wrap,
            Text="列表内   Enter 播放   Ctrl+A 全选   Ctrl+C 复制   Ctrl+↑↓ 调整顺序   Delete 移除   F2 重命名本地歌单   Ctrl+F 搜索"});
        panel.Children.Add(status);
        panel.Children.Add(rows);
        var current=DesktopPreferences.Behavior;
        var values=new Dictionary<string,string>();
        async Task Save(DesktopOptions next)
        {
            if(savingKeys)return;
            savingKeys=true;panel.IsEnabled=false;
            try
            {
                if(Shortcuts!=null&&!Shortcuts.Apply(next)){status.Text="组合键已占用，保留原设置";return;}
                await DesktopPreferences.SetBehaviorAsync(o=>o with{LocalKeys=next.LocalKeys,GlobalKeys=next.GlobalKeys,
                    MediaKeys=next.MediaKeys,KeyBindings=next.KeyBindings});
                current=DesktopPreferences.Behavior;
                status.Text="已保存";
            }
            catch(Exception){Shortcuts?.Apply(current);status.Text="未能保存，已恢复原设置";}
            finally{savingKeys=false;panel.IsEnabled=true;RefreshKeys();}
        }
        void Row(string id,string label,string value)
        {
            values[id]=value;
            var button=new Button{Content=value.Length==0?"未绑定":value,MinWidth=136,HorizontalContentAlignment=HorizontalAlignment.Center};
            rows.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Spacing=6,Margin=new Thickness(0,3,14,3),
                Children={new TextBlock{Text=label,Width=134,VerticalAlignment=VerticalAlignment.Center},button}});
            void Cancel(){recording=null;button.Content=value.Length==0?"未绑定":value;}
            button.LostFocus+=(_,_)=>Cancel();
            button.DetachedFromVisualTree+=(_,_)=>Cancel();
            button.Click+=(_,_)=>{
                button.Focus();button.Content="请按组合键";
                recording=e=>{
                    Cancel();
                    if(e.Key==Key.Escape)return;
                    var gesture=new KeyGesture(e.Key,e.KeyModifiers);
                    var key=e.Key==Key.Delete?"":gesture.ToString();
                    if(key.Length>0)
                    {
                        if(!MatchesKey(key,e)){status.Text="无法识别此按键";return;}
                        if(id.StartsWith("global.")&&!GlobalShortcutParser.TryParse(key,out _))
                        {status.Text="全局键需要有效的修饰键组合";return;}
                        if(e.Key is Key.Tab or Key.Enter or Key.System or Key.None ||
                           e.KeyModifiers==KeyModifiers.Control&&e.Key is Key.F or Key.A or Key.C or Key.Up or Key.Down ||
                           e.KeyModifiers==KeyModifiers.Alt&&e.Key==Key.F4 ||
                           values.Any(pair=>pair.Key!=id&&MatchesKey(pair.Value,e)))
                        {status.Text="已有操作或系统保留键，请换一个组合";return;}
                    }
                    var map=current.KeyBindings==null?new Dictionary<string,string>():new(current.KeyBindings);
                    map[id]=key;
                    _=Save(current with{KeyBindings=map});
                };
            };
        }
        void RefreshKeys()
        {
            rows.Children.Clear();values.Clear();
            local.IsChecked=current.LocalKeys;media.IsChecked=current.MediaKeys;
            var bindings=Shortcuts?.Bindings(current)??new();
            global.IsChecked=bindings.EnableGlobalShortcuts;
            foreach(var (id,label,key) in LocalActions)Row(id,label,BindingFor(current,id,key));
            foreach(var action in Enum.GetValues<ActionId>())
            {
                var label=action switch{ActionId.ShowMainWindow=>"显示窗口",ActionId.LockLyrics=>"锁定歌词",
                    _=>LocalActions.First(item=>item.Id==action.ToString()).Label};
                Row("global."+action,"全局 · "+label,bindings.GetShortcut(action)??"");
            }
        }
        local.Click+=(_,_)=>_=Save(current with{LocalKeys=local.IsChecked==true});
        global.Click+=(_,_)=>_=Save(current with{GlobalKeys=global.IsChecked==true});
        media.Click+=(_,_)=>_=Save(current with{MediaKeys=media.IsChecked==true});
        reset.Click+=(_,_)=>_=Save(current with{LocalKeys=true,GlobalKeys=null,MediaKeys=true,KeyBindings=null});
        RefreshKeys();
        return panel;
    }
}
