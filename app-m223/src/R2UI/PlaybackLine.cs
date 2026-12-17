using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.ComponentModel;

namespace HuayuanPreview.R2;

// Only the realized current row listens to the existing progress clock.
public sealed class PlaybackLine : Border
{
    readonly ScaleTransform scale = new(0,1);
    TrackRow? row;
    CorePresentation? clock;
    bool attached;

    public PlaybackLine()
    {
        VerticalAlignment = VerticalAlignment.Bottom;
        Height = 2;
        Margin = new Thickness(5,0,5,0);
        CornerRadius = new CornerRadius(1);
        IsHitTestVisible = false;
        RenderTransformOrigin = RelativePoint.TopLeft;
        RenderTransform = scale;
        AttachedToVisualTree += (_,_)=>{ attached=true; BindRow(); };
        DetachedFromVisualTree += (_,_)=>{ attached=false; BindRow(); };
        DataContextChanged += (_,_)=>BindRow();
    }

    void BindRow()
    {
        if(row!=null) row.PropertyChanged-=RowChanged;
        row=attached ? DataContext as TrackRow : null;
        if(row!=null) row.PropertyChanged+=RowChanged;
        SyncClock();
    }

    void RowChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName==nameof(TrackRow.IsCurrent)) SyncClock();
    }

    void SyncClock()
    {
        if(clock!=null) clock.ProgressUpdated-=Tick;
        clock=row?.IsCurrent==true ? row.Owner.Host.Player : null;
        if(clock!=null) clock.ProgressUpdated+=Tick;
        Tick();
    }

    void Tick()=>scale.ScaleX=clock?.PlaybackFraction ?? 0;
}
