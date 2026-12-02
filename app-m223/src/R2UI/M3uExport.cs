using System.Text;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace HuayuanPreview.R2;

// R40-B A: m3u8 export. Shared by playlist cards and the queue drawer.
// Only local, resolvable files are written; online/provider items are counted and skipped.
internal static class M3uExport
{
    internal sealed record Row(string Title, string Artist, double Seconds, string? LocalPath, string? SourceType = null);

    // Provider stream handles look like paths but are ephemeral in-process grants ("provider-stream://<guid>").
    // Exporting them would write a dead URI, so the source type decides first and the scheme is a second gate.
    internal static bool IsExportable(Row row)
    {
        if (string.IsNullOrWhiteSpace(row.LocalPath)) return false;
        if (!Path.IsPathFullyQualified(row.LocalPath) || row.LocalPath.Contains("://", StringComparison.Ordinal) ||
            row.LocalPath.Contains('\r') || row.LocalPath.Contains('\n')) return false;
        return string.IsNullOrWhiteSpace(row.SourceType)
            || string.Equals(row.SourceType, "LocalFile", StringComparison.OrdinalIgnoreCase);
    }

    internal static (string Text, int Exported, int Skipped) Build(IEnumerable<Row> rows)
    {
        var builder = new StringBuilder("#EXTM3U\n");
        var exported = 0;
        var skipped = 0;
        foreach (var row in rows)
        {
            if (!IsExportable(row)) { skipped++; continue; }
            var title = string.IsNullOrWhiteSpace(row.Title) ? "未知曲目" : row.Title.Replace('\r', ' ').Replace('\n', ' ');
            var artist = string.IsNullOrWhiteSpace(row.Artist) ? "未知艺术家" : row.Artist.Replace('\r', ' ').Replace('\n', ' ');
            var seconds = double.IsFinite(row.Seconds) ? Math.Max(0, Math.Round(row.Seconds)) : 0;
            builder.Append("#EXTINF:").Append(seconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture)).Append(',').Append(artist).Append(" - ").Append(title).Append('\n');
            builder.Append(row.LocalPath).Append('\n');
            exported++;
        }
        return (builder.ToString(), exported, skipped);
    }

    internal static string Describe(int exported, int skipped) =>
        skipped == 0 ? $"已导出 {exported} 首" : $"已导出 {exported} 首，跳过 {skipped} 首在线曲目";

    // Returns true when a file was written. Never throws; failures surface as a toast reason.
    internal static async Task<bool> ExportAsync(Control anchor, string suggestedName, IEnumerable<Row> rows, Action<string> notify)
    {
        var (text, exported, skipped) = Build(rows);
        if (exported == 0)
        {
            notify(skipped == 0 ? "歌单为空，没有可导出的曲目" : $"跳过了全部 {skipped} 首在线曲目，未生成文件");
            return false;
        }
        var top = TopLevel.GetTopLevel(anchor);
        if (top?.StorageProvider is not { CanSave: true } storage)
        {
            notify("当前环境无法打开保存对话框，导出未完成");
            return false;
        }
        try
        {
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出播放列表",
                SuggestedFileName = suggestedName,
                DefaultExtension = "m3u",
                ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("M3U 播放列表") { Patterns = ["*.m3u"] },
                    new FilePickerFileType("M3U8 播放列表") { Patterns = ["*.m3u8"] }]
            });
            if (file is null) return false;
            await using (var stream = await file.OpenWriteAsync())
            {
                if (stream.CanSeek) stream.SetLength(0);
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                await writer.WriteAsync(text);
            }
            Program.Log("M3U_EXPORT", new { exported, skipped });
            notify(Describe(exported, skipped));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            Program.Log("M3U_EXPORT_FAILED", new { type = error.GetType().Name });
            notify("导出失败，请检查保存位置后重试");
            return false;
        }
    }
}
