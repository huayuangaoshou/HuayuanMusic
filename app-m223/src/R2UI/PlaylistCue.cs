using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.ComponentModel;
using KugouAvaloniaPlayer.ViewModels;
using System.Runtime.CompilerServices;

namespace HuayuanPreview.R2
{
    internal sealed class PlaylistCue : ObservableObject
    {
        bool active;
        public bool Active { get=>active; set=>SetProperty(ref active,value); }

        internal string Title { get; private set; } = "";
        internal void Attach(Grid layout,string title)
        {
            Title=title;
            var bars=new PlayingBars { Width=18, Height=18, VerticalAlignment=VerticalAlignment.Center, IsHitTestVisible=false };
            bars.Bind(Visual.IsVisibleProperty,new Binding(nameof(Active)){ Source=this });
            Grid.SetColumn(bars,layout.ColumnDefinitions.Count);
            layout.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            layout.Children.Add(bars);
        }
    }

    public sealed partial class WorkspaceState
    {
        // Each workspace has a separate namespace. Kugou list ordinals can change on sync.
        readonly Dictionary<string,PlaylistCue> playlistCues=new();
        PlaylistCue CueFor(long id)
        {
            var key=IsKugou && displayedSnapshot is { } snapshot && id>0 && id<=snapshot.Playlists.Count
                ? snapshot.AccountKey+":"+snapshot.Playlists[(int)id-1].ProviderPlaylistId
                : id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if(!playlistCues.TryGetValue(key,out var cue))playlistCues[key]=cue=new();
            return cue;
        }

        TrackRow FromPlaylistPosition(TrackRow row,long id,int index)
        {
            row.SourcePosition=index+1;
            return FromPlaylist(row,id);
        }

        TrackRow FromPlaylist(TrackRow row,long id)
        {
            row.Origin=CueFor(id);
            return row;
        }
    }
}

namespace HuayuanPreview
{
    internal sealed partial class CorePlaybackAdapter
    {
        // Deliberately session-only. Removing an entry and undoing it preserves its object.
        sealed record Member(R2.PlaylistCue Cue,long Slot);
        readonly ConditionalWeakTable<SongItem,Member> playlistOrigins=new();
        Member? playingMember;
        internal bool MatchesPlayingMember(R2.TrackRow row) =>
            playingMember is not { } source || source.Cue!=row.Origin || source.Slot==0 || source.Slot==row.MemberSlot;

        bool SameMember(SongItem entry,R2.TrackRow row) =>
            playlistOrigins.TryGetValue(entry,out var source)
                ? source.Cue==row.Origin && source.Slot==row.MemberSlot : row.Origin==null;

        void SelectMember(SongItem? current)
        {
            playingMember=current!=null && playlistOrigins.TryGetValue(current,out var source) ? source : null;
        }
        R2.PlaylistCue? audibleOrigin;
        internal string? AudiblePlaylistTitle=>audibleOrigin?.Title;

        internal void SetOrigin(SongItem entry,R2.TrackRow row)
        {
            playlistOrigins.Remove(entry);
            if(row.Origin is { } cue)playlistOrigins.Add(entry,new Member(cue,row.MemberSlot));
        }

        internal void SetOrigin(Guid id,R2.TrackRow row)
        {
            if(row.QueueId!=Guid.Empty)return;
            if(root.Player.PlaybackQueue.FirstOrDefault(s=>s.QueueEntryId==id) is { } entry)
                SetOrigin(entry,row);
        }

        void SyncOrigin(SongItem? current)
        {
            R2.PlaylistCue? next=null;
            if(current!=null&&playlistOrigins.TryGetValue(current,out var member))next=member.Cue;
            if(ReferenceEquals(audibleOrigin,next))return;
            if(audibleOrigin!=null)audibleOrigin.Active=false;
            audibleOrigin=next;
            if(next!=null)next.Active=true;
        }
    }
}
