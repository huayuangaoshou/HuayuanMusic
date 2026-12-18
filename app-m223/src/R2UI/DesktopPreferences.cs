using System.Text.Json;
using KugouAvaloniaPlayer.Services;

namespace HuayuanPreview.R2;

internal sealed record DesktopLyricOptions(bool Visible = false, bool Locked = false, int? X = null, int? Y = null, double FontSize = DesktopLyricOptions.DefaultFontSize, bool Serif = false,
    DesktopLyricLayout Layout = DesktopLyricLayout.TwoLine, bool PureMode = false, double LineSpacing = 4,
    string? TextColor = null, string? GlowColor = null, double GlowOpacity = .42, string? FontName = null, int? CenterX = null,
    LyricPreset Preset = LyricPreset.Custom, WallpaperTone Wallpaper = WallpaperTone.Standard,
    CustomLyricStyle? SavedStyle = null, bool? LocalTranslation = null)
{
    internal const double DefaultFontSize = 25;

    internal DesktopLyricOptions SelectPreset(LyricPreset preset)
    {
        if (Preset == preset) return this;
        var saved = SavedStyle ?? new CustomLyricStyle(FontSize, Layout, LineSpacing, TextColor, GlowColor, GlowOpacity);
        var style = preset switch
        {
            LyricPreset.Minimal => new CustomLyricStyle(24, DesktopLyricLayout.SingleLine, 2, null, null, 0),
            LyricPreset.Immersive => new CustomLyricStyle(30, DesktopLyricLayout.TwoLine, 7, null, null, .5),
            LyricPreset.Bilingual => new CustomLyricStyle(28, DesktopLyricLayout.SingleLine, 6, null, null, .25),
            LyricPreset.Clear => new CustomLyricStyle(36, DesktopLyricLayout.TwoLine, 9, null, null, 0),
            _ => saved
        };
        return this with
        {
            Preset = preset, SavedStyle = preset == LyricPreset.Custom ? null : saved,
            FontSize = style.Size, Layout = style.Layout, LineSpacing = style.Spacing,
            TextColor = style.Text, GlowColor = style.Glow, GlowOpacity = style.Opacity,
            LocalTranslation = preset switch { LyricPreset.Minimal => false, LyricPreset.Bilingual => true, _ => null }
        };
    }
}
internal enum LyricPreset { Custom, Minimal, Immersive, Bilingual, Clear }
internal enum WallpaperTone { Standard, Light, Dark, Busy, Auto }
internal sealed record CustomLyricStyle(double Size, DesktopLyricLayout Layout, double Spacing,
    string? Text, string? Glow, double Opacity);
internal enum DesktopLyricLayout { SingleLine, TwoLine, Context }
internal enum DesktopDlcState { Enabled, Disabled, Removed }
internal enum DesktopLyricBackground { Solid, Transparent }
internal sealed record DesktopOptions(bool TrayOnClose = true, bool RestoreQueue = true, bool Dark = false,
    bool MicroFade = true, bool Translation = true, DesktopDlcState Kugou = DesktopDlcState.Enabled,
    float PreMuteVolume = 0.8f, string? DownloadFolder = null, string[]? PreviousDownloadFolders = null,
    bool WatchMusicFolders = true, DesktopLyricBackground LyricBackground = DesktopLyricBackground.Transparent,
    bool FadeBetweenTracks = true, int Palette = 0, int LyricScale = 1,
    int TranslationScale = 1, int LyricSpace = 1, int GlassLevel = 1,
    bool ReduceStageMotion = false, bool CoverColor = true, bool StartLibrary = false,
    int AppearanceMode = 0, int MotionLevel = 1, int BlurLevel = 1,
    bool LocalKeys=true, bool? GlobalKeys=null, bool MediaKeys=true,
    Dictionary<string,string>? KeyBindings=null, long? LastLocalList=null, double LastListOffset=0);

internal static class DesktopPreferences
{
    private static readonly object Gate = new();
    private static readonly string FileName = Path.Combine(AppDataPaths.RoamingRoot, "r2-desktop.json");
    private static Options Current = Read();
    internal static string Quality { get { lock (Gate) return Current.Quality; } }
    internal static string[] Recent { get { lock (Gate) return Current.Recent.ToArray(); } }
    internal static DesktopLyricOptions DesktopLyrics { get { lock (Gate) return Current.Lyrics ?? new(); } }
    internal static DesktopOptions Behavior { get { lock (Gate) return Current.Behavior ?? new(); } }
    internal static string DownloadFolder => DownloadFolderFor(Behavior);
    internal static string DownloadFolderFor(DesktopOptions options)
    {
        if (options.DownloadFolder is { Length: > 0 } folder) return folder;
        var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic, Environment.SpecialFolderOption.DoNotVerify);
        if (music.Length == 0)
            music = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music");
        return Path.Combine(music, "HuayuanMusic", "Downloads");
    }
    internal static Task SetBehaviorAsync(Func<DesktopOptions, DesktopOptions> change) =>
        UpdateAsync(options => options with { Behavior = change(options.Behavior ?? new()) });
    internal static Task SetDesktopLyricsAsync(DesktopLyricOptions options) =>
        UpdateAsync(current => current with { Lyrics = options });

    internal static Task ChooseQualityAsync(string quality) =>
        UpdateAsync(options => options with { Quality = quality });
    internal static Task RememberAsync(string query) => UpdateAsync(options => options with
    {
        Recent = new[] { query }.Concat(options.Recent).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray()
    });
    internal static Task ClearRecentAsync() => UpdateAsync(options => options with { Recent = [] });

    private static Task UpdateAsync(Func<Options, Options> update) => Task.Run(() =>
    {
        lock (Gate)
        {
            var next = update(Current);
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            var temp = FileName + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(next));
            File.Move(temp, FileName, overwrite: true);
            Current = next;
        }
    });

    private static Options Read()
    {
        try
        {
            if (File.Exists(FileName) && new FileInfo(FileName).Length < 65536)
            {
                var result = JsonSerializer.Deserialize<Options>(File.ReadAllText(FileName));
                if (result is { Quality: "standard" or "320" or "flac", Recent: not null }) return result;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new("standard", []);
    }
    private sealed record Options(string Quality, string[] Recent, DesktopLyricOptions? Lyrics = null, DesktopOptions? Behavior = null);
}
