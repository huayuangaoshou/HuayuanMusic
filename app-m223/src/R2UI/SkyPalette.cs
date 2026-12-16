using Avalonia;
using Avalonia.Media;

namespace HuayuanPreview.R2;

public partial class R2ShellView
{
    private static readonly string[] PaletteNames =
        ["晨曦粉蓝紫","星海极光","桃花微醺","冰川月光","薄荷初夏","曜石黑","暮色粉蓝","深夜星蓝"];
    // Accent endpoints are dark enough for the white transport glyphs.
    private static readonly (string Dawn,string Dusk,string Start,string End)[] Palettes =
    [
        ("#FFB5D8","#A9D7FF",DesignTokens.BrandRose,DesignTokens.BrandSky),
        ("#BF9BFF","#608AFF","#8733AC","#2651B7"),
        ("#FF989D","#FFD299","#B52B60","#A74C17"),
        ("#C1F4FF","#94B6EF","#126697","#4858A3"),
        ("#A4EACE","#92D8FF","#00705B","#236699"),
        ("#A9A8BC","#8188A2","#414154","#202437"),
        ("#FF9CC4","#AB9EFA","#AA3C74","#6845B5"),
        ("#D087C8","#557EF5","#94468C","#3D57B5")
    ];

    private static double SizeFactor(int index) => index switch { 0=>.84, 2=>1.16, 3=>1.32, _=>1 };

    private void ApplyPalette(DesktopOptions options)
    {
        motionLevel = Math.Clamp(options.MotionLevel,0,2);
        Resources["OpticalSpread"] = options.BlurLevel switch { 0 => .35, 2 => 2.4, _ => 1.0 };
        ConfigureAppearance(options.AppearanceMode);
        var index=ResolvePalette(options, DateTime.Now.Hour, SystemDark);
        if (options.AppearanceMode != 0 && Window is { } owner)
            owner.RequestedThemeVariant = index == 7 ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        var colors=Palettes[index];
        var strength=options.GlassLevel switch {0=>.18,2=>.62,_=>.38};
        DockOptics.Opacity=options.GlassLevel switch {0=>.25,2=>1,_=>.8};
        CoverTint.Opacity=options.CoverColor ? strength : 0;
        AlbumGlow.Opacity=options.CoverColor ? strength * .65 : 0;
        if (matchCover != options.CoverColor)
        {
            matchCover = options.CoverColor;
            SampleAlbumLight();
        }
        reduceMotion=!PageMotion || options.ReduceStageMotion;
        if (lyricOpen) StartStage();
        else SyncDrift();
        foreach(var key in new[]{"GlassPinkGlow","GlassBlueGlow","R2BrandGradient","SourceRail","SourceLight","R2Accent","R2Tint"})
            Resources.Remove(key);
        if(index==0 && options.GlassLevel==1)return;

        static LinearGradientBrush Ramp(Color a, Color b) => new()
        {
            StartPoint=RelativePoint.TopLeft, EndPoint=RelativePoint.BottomRight,
            GradientStops=new(){new(a,0),new(b,1)}
        };
        RadialGradientBrush Halo(Color color, double x, double y)
        {
            var origin=new RelativePoint(x,y,RelativeUnit.Relative);
            return new RadialGradientBrush
            {
                Center=origin, GradientOrigin=origin, Opacity=strength,
                RadiusX=new RelativeScalar(.74,RelativeUnit.Relative),
                RadiusY=new RelativeScalar(.85,RelativeUnit.Relative),
                GradientStops=new(){new(color,0),new(Colors.Transparent,1)}
            };
        }
        var a=Color.Parse(colors.Dawn);
        var b=Color.Parse(colors.Dusk);
        var dawn = Halo(a,.18,.06);
        var brand = Ramp(Color.Parse(colors.Start),Color.Parse(colors.End));
        var rail = Ramp(a,b);
        if (index == 0)
        {
            dawn.GradientStops.Insert(1,new(DesignTokens.MistViolet,.58));
            brand.GradientStops.Insert(1,new(DesignTokens.BrandIris,.51));
            rail.GradientStops.Insert(1,new(DesignTokens.MistViolet,.48));
        }
        Resources["GlassPinkGlow"]=dawn;
        Resources["GlassBlueGlow"]=Halo(b,.87,.94);
        Resources["R2BrandGradient"]=brand;
        Resources["R2Accent"]=new SolidColorBrush(Color.Parse(colors.Start));

        rail.Opacity=strength*.65;
        Resources["SourceRail"]=rail;
        if (index != 0) Resources["SourceLight"]=Ramp(a,b);
        Resources["R2Tint"]=new SolidColorBrush(index == 0 ? DesignTokens.MistViolet : a,.22);
    }
}
