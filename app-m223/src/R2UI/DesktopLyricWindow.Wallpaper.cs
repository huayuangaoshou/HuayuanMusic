using Avalonia.Media;
using Avalonia.Threading;
using SkiaSharp;

namespace HuayuanPreview.R2;

internal sealed partial class DesktopLyricWindow
{
    private readonly DispatcherTimer wallpaperTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private WallpaperTone detectedTone;
    private DateTime? wallpaperStamp;
    private bool readingWallpaper;

    private void StopWallpaper()
    {
        wallpaperTimer.Stop();
        wallpaperTimer.Tick -= ReadWallpaper;
    }

    private void RefreshWallpaper()
    {
        var tone = layout.Children.Contains(backgroundPlate) ? WallpaperTone.Standard : appearance.Wallpaper;
        if (tone == WallpaperTone.Auto && placed && IsVisible && OperatingSystem.IsWindows())
        {
            if (!wallpaperTimer.IsEnabled)
            {
                wallpaperTimer.Tick += ReadWallpaper;
                wallpaperTimer.Start();
                ReadWallpaper(null, EventArgs.Empty);
            }
        }
        else StopWallpaper();
        ApplyContrast(tone == WallpaperTone.Auto ? detectedTone : tone);
    }

    private void ApplyContrast(WallpaperTone tone)
    {
        bool clear = appearance.Preset == LyricPreset.Clear;
        bool light = tone == WallpaperTone.Light;
        var pending = light ? DesignTokens.LightText : clear ? Colors.White : DesignTokens.LyricPending;
        var text = ParseColor(appearance.TextColor, pending);
        var glowColor = ParseColor(appearance.GlowColor, light ? Colors.White : DesignTokens.DesktopLyricGlow);
        current.SetAppearance(text, glowColor, appearance.GlowOpacity, tone, clear);
        outgoing.SetAppearance(text, glowColor, appearance.GlowOpacity, tone, clear);
        translation.SetAppearance(light ? DesignTokens.LightText : DesignTokens.LyricTranslation, glowColor, 0, tone, clear);
        var context = light ? DesignTokens.LightSub : DesignTokens.LyricContext;
        previousLine.SetAppearance(context, glowColor, 0, tone, clear);
        next.SetAppearance(context, glowColor, 0, tone, clear);
    }

    private async void ReadWallpaper(object? sender, EventArgs args)
    {
        if (readingWallpaper) return;
        readingWallpaper = true;
        try
        {
            var previous = wallpaperStamp;
            var result = await Task.Run(() => InspectCache(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), previous));
            if (!wallpaperTimer.IsEnabled || !IsVisible || result.Stamp == previous) return;
            wallpaperStamp = result.Stamp;
            if (detectedTone == result.Tone) return;
            detectedTone = result.Tone;
            ApplyContrast(detectedTone);
        }
        finally { readingWallpaper = false; }
    }

    private static (DateTime? Stamp, WallpaperTone Tone) InspectCache(string root, DateTime? previous)
    {
        try
        {
            // Do not follow wallpaper source paths, capture windows or retain any pixels.
            if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\") ||
                new DriveInfo(Path.GetPathRoot(root)!).DriveType != DriveType.Fixed) return default;
            var folder = new DirectoryInfo(Path.Combine(root, "Microsoft", "Windows", "Themes"));
            for (var parent = folder; parent != null; parent = parent.Parent)
                if (!parent.Exists || (parent.Attributes & FileAttributes.ReparsePoint) != 0) return default;
            var file = new FileInfo(Path.Combine(folder.FullName, "TranscodedWallpaper"));
            if (!file.Exists || file.Length is <= 0 or > 32 * 1024 * 1024 || (file.Attributes & FileAttributes.ReparsePoint) != 0) return default;
            var stamp = file.LastWriteTimeUtc;
            if (stamp == previous) return (stamp, default);
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return (stamp, ClassifyWallpaper(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return default;
        }
    }

    private static WallpaperTone ClassifyWallpaper(Stream stream)
    {
        using var codec = SKCodec.Create(stream);
        if (codec == null) return WallpaperTone.Standard;
        var size = codec.GetScaledDimensions(.03125f);
        if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 4194304)
            return WallpaperTone.Standard;
        using var image = new SKBitmap();
        if (!image.TryAllocPixels(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul)))
            return WallpaperTone.Standard;
        if (codec.GetPixels(image.Info, image.GetPixels()) != SKCodecResult.Success) return WallpaperTone.Standard;
        double sum = 0, squares = 0;
        const int samples = 32 * 18;
        for (int y = 0; y < 18; y++)
        for (int x = 0; x < 32; x++)
        {
            var c = image.GetPixel((2 * x + 1) * size.Width / 64, (2 * y + 1) * size.Height / 36);
            double luma = .2126 * c.Red + .7152 * c.Green + .0722 * c.Blue;
            sum += luma;
            squares += luma * luma;
        }
        double mean = sum / samples;
        if (squares / samples - mean * mean > 52 * 52) return WallpaperTone.Busy;
        return mean > 165 ? WallpaperTone.Light : mean < 95 ? WallpaperTone.Dark : WallpaperTone.Standard;
    }
}
