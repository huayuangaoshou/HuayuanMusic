using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using HuayuanMusic.Provider.Kugou;
using HuayuanMusic.Provider.Netease;
using HuayuanMusic.Provider.Qq;

namespace HuayuanPreview.R2;

public sealed partial class ShellModel
{
    internal string? DownloadingTrack { get; private set; }
    internal int? DownloadPercent { get; private set; }
    internal event Action? DownloadChanged;

    internal void SetDownloadState(string? identity, int? percent = null)
    {
        DownloadingTrack = identity;
        DownloadPercent = percent;
        DownloadChanged?.Invoke();
    }

    private HashSet<string> downloadedNames = new(StringComparer.OrdinalIgnoreCase);
    private CoreTrack[]? indexedDownloads;
    private DesktopOptions? indexedOptions;
    private HashSet<string> downloadedPaths = new(StringComparer.OrdinalIgnoreCase);

    internal bool IsDownloaded(TrackRow row)
    {
        var tracks = Player.State.Tracks;
        var options = DesktopPreferences.Behavior;
        if (!ReferenceEquals(tracks, indexedDownloads) || !ReferenceEquals(options, indexedOptions))
        {
            indexedDownloads = tracks;
            indexedOptions = options;
            var roots = new[] { DesktopPreferences.DownloadFolderFor(options) }
                .Concat(options.PreviousDownloadFolders ?? []).Select(Path.TrimEndingDirectorySeparator)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            downloadedPaths = tracks.Where(track => Path.IsPathFullyQualified(track.Key) &&
                Path.GetDirectoryName(track.Key) is { } parent && roots.Contains(parent) &&
                Path.GetExtension(track.Key).ToLowerInvariant() is ".flac" or ".mp3" or ".m4a" or ".ogg")
                .Select(track => track.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            downloadedNames = downloadedPaths.Select(key => Path.GetFileNameWithoutExtension(key))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        return row.IsProviderTrack ? downloadedNames.Contains(DesktopSongDownload.FileStem(row.Singer, row.Name))
            : downloadedPaths.Contains(row.Track.Key);
    }
}

public partial class R2ShellView
{
    private CancellationTokenSource? downloadRequest;

    private void CancelKugouDownload()
    {
        if (model?.DownloadingTrack?.StartsWith(CorePlaybackAdapter.NeteasePrefix, StringComparison.Ordinal) != true)
            downloadRequest?.Cancel();
    }

    internal async Task DownloadSongAsync(TrackRow row)
    {
        if (model is not { } shell || !row.CanDownload) return;
        if (row.IsDownloaded) { ShowToast("这首歌已下载"); return; }
        if (downloadRequest != null) { ShowToast("已有歌曲正在下载"); return; }
        using var request = new CancellationTokenSource();
        downloadRequest = request;
        shell.SetDownloadState(row.CatalogIdentity);
        var progress = new Progress<int>(value =>
        {
            if (!ReferenceEquals(downloadRequest, request)) return;
            shell.SetDownloadState(row.CatalogIdentity, value);
        });
        try
        {
            ShowToast("正在下载歌曲…");
            var quality = DesktopPreferences.Quality;
            var folder = DesktopPreferences.DownloadFolder;
            var report = ((IProgress<int>)progress).Report;
            string path = row.IsNeteaseTrack
                ? await SaveNeteaseDownloadAsync(shell.Adapter.GetNetease(), row, quality, folder, report, request.Token)
                : row.IsQqTrack
                    ? await SaveQqDownloadAsync(shell.Adapter.GetQq(), row, folder, report, request.Token)
                    : await shell.Concept.SaveDesktopSongAsync(row.Track.Key, quality, folder, report, request.Token);
            while (shell.Adapter.State.Importing)
                await Task.Delay(150, request.Token);
            await shell.Adapter.ImportFilesAsync([path], request.Token);
            bool imported = shell.Adapter.State.Tracks.Any(track =>
                string.Equals(track.Key, path, StringComparison.OrdinalIgnoreCase));
            shell.LocalWorkspace.RefreshPlayingRows();
            shell.RefreshBuiltKugouRows();
            if (row.IsNeteaseTrack) shell.NeteaseWorkspace.RefreshPlayingRows();
            row.Refresh();
            ShowToast(imported ? $"已下载：{Path.GetFileName(path)}" : "歌曲已保存，请从下载目录导入曲库");
        }
        catch (OperationCanceledException) { ShowToast("已取消下载"); }
        catch (NeteasePreviewDownloadException error) { ShowToast(error.Message); }
        catch (QqMediaDeniedException error)
        {
            shell.Adapter.MarkQqMediaDenied(row, error.Message);
            Program.Log("QQ_DOWNLOAD_DENIED", new { reason = "no-media" });
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
        {
            ShowToast("暂时无法下载这首歌，请检查音质权限和下载位置");
            Program.Log("DESKTOP_SONG_DOWNLOAD_FAILED", new { type = error.GetType().Name });
        }
        finally
        {
            downloadRequest = null;
            shell.SetDownloadState(null);
        }
    }

    private static async Task<string> SaveNeteaseDownloadAsync(NeteaseProvider provider, TrackRow row, string quality,
        string folder, Action<int> progress, CancellationToken ct)
    {
        using var audio = await provider.OpenDownloadAsync(row.NeteaseId, quality, progress, ct).ConfigureAwait(false);
        return await SaveAudioAsync(audio, row, folder, progress, ct).ConfigureAwait(false);
    }

    // R45-a: signed-in plain MP3 tier. No decryption anywhere — the server either hands over a purl or it does not.
    private static async Task<string> SaveQqDownloadAsync(QqProvider provider, TrackRow row, string folder,
        Action<int> progress, CancellationToken ct)
    {
        var source = row.QqSource ?? throw new InvalidDataException("缺少 QQ 曲目信息");
        var (_, stream) = await provider.OpenPlaybackAsync(source.Mid, source.MediaMid, ct).ConfigureAwait(false);
        using var audio = stream;
        return await SaveAudioAsync(audio, row, folder, progress, ct, requiredExtension: ".mp3").ConfigureAwait(false);
    }

    private static async Task<string> SaveAudioAsync(MemoryStream audio, TrackRow row, string folder,
        Action<int> progress, CancellationToken ct, string? requiredExtension = null)
    {
        var extension = DesktopSongDownload.Identify(audio);
        if (requiredExtension is not null && extension != requiredExtension)
            throw new InvalidDataException("QQ 音乐未返回标准 MP3 音频");
        var stem = DesktopSongDownload.FileStem(row.Singer, row.Name);
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var bytes = audio.GetBuffer().AsMemory(0, checked((int)audio.Length));
                progress(90);
                await file.WriteAsync(bytes, ct).ConfigureAwait(false);
                progress(99);
            }

            ct.ThrowIfCancellationRequested();
            for (int index = 1; index <= 1000; index++)
            {
                var filename = index == 1 ? stem : $"{stem} ({index})";
                var destination = Path.Combine(folder, filename + extension);
                try
                {
                    File.Move(temporary, destination);
                    progress(100);
                    return destination;
                }
                catch (IOException) when (File.Exists(destination)) { }
            }
            throw new IOException("没有可用的下载文件名");
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private void OpenDownloadFolder()
    {
        try
        {
            var folder = DesktopPreferences.DownloadFolder;
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException)
        { ShowToast("暂时无法打开下载目录"); }
    }
}
