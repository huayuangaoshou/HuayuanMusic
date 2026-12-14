using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using KuGou.Net.Abstractions.Models;
using KugouAvaloniaPlayer.Models;

namespace KugouAvaloniaPlayer.ViewModels;

public partial class SongItem : ObservableObject
{
    // Empty on catalog/favorite/history records; nonempty identifies one queue occurrence.
    public Guid QueueEntryId { get; set; }
    public SongItem NewQueueEntry() => new() {
        QueueEntryId=Guid.NewGuid(), LocalTrackId=LocalTrackId, LocalFilePath=LocalFilePath,
        LocalSourceType=LocalSourceType, RemoteUrl=RemoteUrl, Hash=Hash, FileId=FileId,
        Name=Name, Singer=Singer, AlbumId=AlbumId, AlbumAudioId=AlbumAudioId,
        AlbumName=AlbumName, AudioId=AudioId, Cover=Cover, DurationSeconds=DurationSeconds,
        PlaybackSource=PlaybackSource, Singers=new(Singers)
    };

    [ObservableProperty]
    public partial string AlbumId { get; set; } = "";

    [ObservableProperty]
    public partial long AlbumAudioId { get; set; }

    [ObservableProperty]
    public partial string AlbumName { get; set; } = "";

    [ObservableProperty]
    public partial long AudioId { get; set; }

    [ObservableProperty]
    public partial string? Cover { get; set; } = "avares://HuayuanMusic.P1/Assets/default_song.webp";

    [ObservableProperty]
    public partial double DurationSeconds { get; set; }

    [ObservableProperty]
    public partial long FileId { get; set; }

    public string Hash { get; init; } = "";

    [ObservableProperty]
    public partial bool IsPlaying { get; set; }

    private string? localFilePath;
    public string? LocalFilePath { get => localFilePath; init => localFilePath = value; }

    internal void RefreshLocalPath(SongItem current)
    {
        if (LocalSourceType != "LocalFile" || current.LocalSourceType != "LocalFile" ||
            LocalTrackId <= 0 || LocalTrackId != current.LocalTrackId || LocalFilePath == current.LocalFilePath) return;
        localFilePath = current.LocalFilePath;
        Cover = current.Cover;
        OnPropertyChanged(nameof(LocalFilePath));
    }

    [ObservableProperty]
    public partial string? LocalSourceType { get; set; }

    [ObservableProperty]
    public partial long LocalTrackId { get; set; }

    public string? RemoteUrl { get; init; }

    [JsonIgnore]
    public string TemporaryLyricHash { get; set; } = "";

    [JsonIgnore]
    public string TemporaryLyricName { get; set; } = "";

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial SongPlaybackSource PlaybackSource { get; set; } = SongPlaybackSource.Default;

    [ObservableProperty]
    public partial string Singer { get; set; } = "";

    public List<SingerLite> Singers { get; set; } = new();

    public string DisplayTitle => NormalizeDisplayTitle(Name, Singer);

    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(DisplayTitle));
    }

    partial void OnSingerChanged(string value)
    {
        OnPropertyChanged(nameof(DisplayTitle));
    }

    private static string NormalizeDisplayTitle(string name, string singer)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;

        if (string.IsNullOrWhiteSpace(singer))
            return name;

        var trimmedName = name.Trim();
        var trimmedSinger = singer.Trim();
        var separators = new[] { " - ", "-", "–", "—", ":", "：" };

        foreach (var separator in separators)
        {
            var prefix = trimmedSinger + separator;
            if (trimmedName.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
                return trimmedName[prefix.Length..].Trim();
        }

        return trimmedName;
    }

    public static bool operator ==(SongItem? a, SongItem? b) =>
        ReferenceEquals(a, b) ||
        (a is not null && b is not null &&
         (a.QueueEntryId!=Guid.Empty || b.QueueEntryId!=Guid.Empty
          ? a.QueueEntryId!=Guid.Empty && a.QueueEntryId==b.QueueEntryId
          : (!string.IsNullOrWhiteSpace(a.LocalFilePath) && a.LocalFilePath==b.LocalFilePath) ||
            (!string.IsNullOrWhiteSpace(a.Hash) && a.Hash==b.Hash)));

    public static bool operator !=(SongItem? a, SongItem? b) => !(a == b);

    public override bool Equals(object? obj) => obj is SongItem item && this == item;

    public override int GetHashCode() => QueueEntryId!=Guid.Empty ? QueueEntryId.GetHashCode() : HashCode.Combine(string.IsNullOrWhiteSpace(LocalFilePath) ? Hash : LocalFilePath);
}

public partial class PlaylistItem : ObservableObject
{
    [ObservableProperty]
    public partial int Count { get; set; }

    [ObservableProperty]
    public partial string Cover { get; set; } = "avares://HuayuanMusic.P1/Assets/default_song.webp";

    [ObservableProperty]
    public partial string Id { get; set; } = "";

    [ObservableProperty]
    public partial long ListId { get; set; }

    [ObservableProperty]
    public partial string? LocalPath { get; set; }

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string Subtitle { get; set; } = "";

    [ObservableProperty]
    public partial PlaylistType Type { get; set; }

    [ObservableProperty]
    public partial int UserPlaylistType { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial bool IsLikePlaylist { get; set; }
}
