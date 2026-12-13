using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Avalonia.Threading;

namespace HuayuanPreview.R2;

public partial class R2ShellView
{
    private int motionLevel = 1;
    private bool PageMotion => motionLevel != 0 && !DesignTokens.ShaderDegrade;
    private readonly DispatcherTimer appearanceClock = new();
    private Window? appearanceOwner;
    private IPlatformSettings? systemAppearance;
    private bool SystemDark => systemAppearance?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark;

    internal static int ResolvePalette(DesktopOptions options, int hour, bool dark) =>
        options.AppearanceMode switch
        {
            1 => dark ? 7 : 0,
            2 => hour switch { < 6 or >= 21 => 7, >= 17 => 6, _ => 0 },
            _ => Math.Clamp(options.Palette, 0, Palettes.Length - 1)
        };

    private void InitializeAppearance()
    {
        appearanceClock.Tick += (_,_) => ApplyPalette(DesktopPreferences.Behavior);
        AttachedToVisualTree += (_,_) =>
        {
            appearanceOwner = Window;
            if (appearanceOwner == null) return;
            appearanceOwner.PropertyChanged += WindowActivity;
            appearanceOwner.Activated += ResumeAppearance;
            ApplyPalette(DesktopPreferences.Behavior);
        };
        DetachedFromVisualTree += (_,_) =>
        {
            if (appearanceOwner != null)
            {
                appearanceOwner.PropertyChanged -= WindowActivity;
                appearanceOwner.Activated -= ResumeAppearance;
            }
            appearanceOwner = null;
            ConfigureAppearance(0);
            SetAmbientMotion(false);
        };
    }

    private void WindowActivity(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty) SyncDrift();
    }

    private void ResumeAppearance(object? sender, EventArgs args)
    {
        if (DesktopPreferences.Behavior.AppearanceMode == 2) ApplyPalette(DesktopPreferences.Behavior);
        SyncDrift();
    }

    private void SystemChanged(object? sender, PlatformColorValues values)
    {
        if (appearanceOwner != null && DesktopPreferences.Behavior.AppearanceMode == 1)
            ApplyPalette(DesktopPreferences.Behavior);
    }

    private void ConfigureAppearance(int mode)
    {
        appearanceClock.Stop();
        var source = mode == 1 && appearanceOwner != null ? this.GetPlatformSettings() : null;
        if (source != systemAppearance)
        {
            if (systemAppearance != null) systemAppearance.ColorValuesChanged -= SystemChanged;
            systemAppearance = source;
            if (source != null) source.ColorValuesChanged += SystemChanged;
        }
        if (mode != 2 || appearanceOwner == null) return;
        var now = DateTime.Now;
        int next = now.Hour switch { < 6 => 6, < 17 => 17, < 21 => 21, _ => 30 };
        appearanceClock.Interval = now.Date.AddHours(next) - now + TimeSpan.FromSeconds(1);
        appearanceClock.Start();
    }
}
