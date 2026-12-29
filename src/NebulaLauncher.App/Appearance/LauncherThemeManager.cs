using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using NebulaLauncher.Core.Appearance;

namespace NebulaLauncher.App.Appearance;

public static class LauncherThemeManager
{
    private static readonly ConcurrentDictionary<string, ImageSource> BackgroundCache = new(StringComparer.Ordinal);

    public static void Apply(ResourceDictionary resources, LauncherSkinDefinition skin)
    {
        var palette = skin.Palette;
        SetBrush(resources, "TextBrush", palette.Text);
        SetBrush(resources, "MutedBrush", palette.Muted);
        SetBrush(resources, "AccentBrush", palette.Accent);
        SetBrush(resources, "PanelBrush", palette.Panel);
        SetBrush(resources, "SurfaceBrush", palette.Surface);
        SetBrush(resources, "CardBrush", palette.Card);
        SetBrush(resources, "CardBorderBrush", palette.CardBorder);
        SetBrush(resources, "LineBrush", palette.Line);
        SetBrush(resources, "QuietButtonBgBrush", palette.QuietButtonBg);
        SetBrush(resources, "QuietButtonFgBrush", palette.QuietButtonFg);
        SetBrush(resources, "QuietButtonBorderBrush", palette.QuietButtonBorder);
        SetBrush(resources, "PrimaryButtonBgBrush", palette.PrimaryButtonBg);
        SetBrush(resources, "PrimaryButtonFgBrush", palette.PrimaryButtonFg);
        SetBrush(resources, "PrimaryButtonBorderBrush", palette.PrimaryButtonBorder);
        SetBrush(resources, "InputBgBrush", palette.InputBg);
        SetBrush(resources, "InputFgBrush", palette.InputFg);
        SetBrush(resources, "InputBorderBrush", palette.InputBorder);
        SetBrush(resources, "SelectionBrush", palette.SelectionBg);
        SetBrush(resources, "TabFgBrush", palette.TabFg);
        SetBrush(resources, "TabHoverBgBrush", palette.TabHoverBg);
        SetBrush(resources, "TabSelectedBgBrush", palette.TabSelectedBg);
        SetBrush(resources, "TabSelectedFgBrush", palette.TabSelectedFg);
        SetBrush(resources, "SwitchTrackBgBrush", palette.SwitchTrackBg);
        SetBrush(resources, "SwitchTrackBorderBrush", palette.SwitchTrackBorder);
        SetBrush(resources, "SwitchThumbBrush", palette.SwitchThumb);
        SetBrush(resources, "SwitchCheckedBgBrush", palette.SwitchCheckedBg);
        SetBrush(resources, "SwitchCheckedBorderBrush", palette.SwitchCheckedBorder);
        SetBrush(resources, "SwitchCheckedThumbBrush", palette.SwitchCheckedThumb);
        SetBrush(resources, "OverlayBackdropBrush", palette.OverlayBackdrop);
        SetBrush(resources, "MenuBgBrush", palette.MenuBg);
        SetBrush(resources, "MenuBorderBrush", palette.MenuBorder);
        SetBrush(resources, "MenuHoverBgBrush", palette.MenuHoverBg);
        SetBrush(resources, "DetailBgBrush", palette.DetailBg);
        SetBrush(resources, "DetailSidebarBgBrush", palette.DetailSidebarBg);
        SetBrush(resources, "DetailContentBgBrush", palette.DetailContentBg);
        SetBrush(resources, "MediaRailBgBrush", palette.MediaRailBg);
        SetBrush(resources, "MediaRailBorderBrush", palette.MediaRailBorder);
        SetBrush(resources, "PreviewBgBrush", palette.PreviewBg);
    }

    public static ImageSource? GetBackgroundImage(LauncherSkinDefinition skin, ImageSource? builtInDefaultWallpaper)
    {
        if (skin.Background.UseBuiltInWallpaperAsset && builtInDefaultWallpaper is not null)
            return builtInDefaultWallpaper;
        return BackgroundCache.GetOrAdd(skin.Id, _ => BuildProceduralBackground(skin.Background));
    }

    private static ImageSource BuildProceduralBackground(LauncherSkinBackground bg)
    {
        const double width = 1920;
        const double height = 1080;
        var group = new DrawingGroup();
        var top = ParseColor(bg.TopColor);
        var mid = ParseColor(bg.MidColor);
        var bottom = ParseColor(bg.BottomColor);
        var sky = new LinearGradientBrush
        {
            StartPoint = new Point(0.05, 0),
            EndPoint = new Point(0.95, 1)
        };
        sky.GradientStops.Add(new GradientStop(top, 0));
        sky.GradientStops.Add(new GradientStop(mid, 0.52));
        sky.GradientStops.Add(new GradientStop(bottom, 1));
        sky.Freeze();
        group.Children.Add(new GeometryDrawing(sky, null, new RectangleGeometry(new Rect(0, 0, width, height))));

        var primaryGlow = ParseColor(bg.PrimaryGlowColor);
        var primaryBrush = new RadialGradientBrush(primaryGlow, Color.FromArgb(0, primaryGlow.R, primaryGlow.G, primaryGlow.B))
        {
            Center = new Point(0.28, 0.34),
            GradientOrigin = new Point(0.28, 0.34),
            RadiusX = 0.52,
            RadiusY = 0.56
        };
        primaryBrush.Freeze();
        group.Children.Add(new GeometryDrawing(primaryBrush, null, new RectangleGeometry(new Rect(0, 0, width, height))));

        var secondaryGlow = ParseColor(bg.SecondaryGlowColor);
        var secondaryBrush = new RadialGradientBrush(secondaryGlow, Color.FromArgb(0, secondaryGlow.R, secondaryGlow.G, secondaryGlow.B))
        {
            Center = new Point(0.76, 0.68),
            GradientOrigin = new Point(0.76, 0.68),
            RadiusX = 0.48,
            RadiusY = 0.52
        };
        secondaryBrush.Freeze();
        group.Children.Add(new GeometryDrawing(secondaryBrush, null, new RectangleGeometry(new Rect(0, 0, width, height))));

        // Deterministic subtle starlight / frosted shimmer specks (no runtime randomness).
        var starBase = ParseColor(bg.StarColor);
        var specks = new GeometryGroup();
        uint seed = (uint)(top.R * 73856093 ^ mid.G * 19349663 ^ primaryGlow.B * 83492791);
        var count = bg.IsLight ? 28 : 64;
        for (var i = 0; i < count; i++)
        {
            seed = unchecked(seed * 1664525u + 1013904223u);
            var x = (seed % 1900) + 10;
            seed = unchecked(seed * 1664525u + 1013904223u);
            var y = (seed % 1060) + 10;
            var radius = bg.IsLight ? 1.4 + (i % 3) * 0.7 : 0.9 + (i % 4) * 0.45;
            specks.Children.Add(new EllipseGeometry(new Point(x, y), radius, radius));
        }
        specks.Freeze();
        var speckBrush = new SolidColorBrush(Color.FromArgb((byte)(starBase.A * 0.65), starBase.R, starBase.G, starBase.B));
        speckBrush.Freeze();
        group.Children.Add(new GeometryDrawing(speckBrush, null, specks));

        group.Freeze();
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private static void SetBrush(ResourceDictionary resources, string key, string hex)
    {
        var brush = new SolidColorBrush(ParseColor(hex));
        brush.Freeze();
        resources[key] = brush;
    }

    internal static Color ParseColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
