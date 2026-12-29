using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Appearance;
using Shapes = System.Windows.Shapes;

namespace NebulaLauncher.App.Controls;

public sealed class HexTileButton : Button
{
    public static readonly DependencyProperty IsKeyboardSelectedProperty = DependencyProperty.Register(
        nameof(IsKeyboardSelected), typeof(bool), typeof(HexTileButton), new PropertyMetadata(false));
    public bool IsKeyboardSelected { get => (bool)GetValue(IsKeyboardSelectedProperty); set => SetValue(IsKeyboardSelectedProperty, value); }
    private static readonly DependencyPropertyKey RuntimeKindPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(RuntimeKind), typeof(int), typeof(HexTileButton), new PropertyMetadata(0));
    public static readonly DependencyProperty RuntimeKindProperty = RuntimeKindPropertyKey.DependencyProperty;
    public int RuntimeKind => (int)GetValue(RuntimeKindProperty);
    private readonly ContentControl _iconPresenter;
    private readonly double _iconSize;
    private readonly bool _isCategory;
    private readonly bool _animationsEnabled;
    private bool _loadedForMotion;
    internal HexTileFrameMotion? FrameMotion { get; }
    private readonly string _name;
    public void SetRunning(bool running)
    {
        SetValue(RuntimeKindPropertyKey, !_isCategory && running ? Math.Max(1, RuntimeKind) : 0);
    }
    public void SetRuntimePresence(ApplicationRuntimePresence? state, string description)
    {
        SetValue(RuntimeKindPropertyKey, !_isCategory && state?.IsRunning == true ? state.HasWindows ? 1 : 2 : 0);
        ToolTip = _name + "\n" + description;
        System.Windows.Automation.AutomationProperties.SetHelpText(this, description);
        System.Windows.Automation.AutomationProperties.SetItemStatus(this, description);
    }

    public void SetIcon(ImageSource image)
    {
        _iconPresenter.Visibility = Visibility.Visible;
        if (_iconPresenter.Content is Image current)
        {
            if (!ReferenceEquals(current.Source, image)) current.Source = image;
            return;
        }
        _iconPresenter.Content = new Image
        {
            Source = image, Width = _iconSize, Height = _iconSize, Stretch = Stretch.Uniform
        };
    }

    internal void BeginIconLoad() => _iconPresenter.Visibility = Visibility.Hidden;

    internal void ResetIcon()
    {
        _iconPresenter.Content = CreateFallbackIcon(_iconSize);
        _iconPresenter.Visibility = Visibility.Visible;
    }

    public HexTileButton(SceneTile tile, bool animationsEnabled = true, double iconScalePercent = 50,
        LauncherSkinPalette? skinPalette = null)
    {
        var palette = skinPalette ?? LauncherSkins.Default.Palette;
        var tileBase = (Color)ColorConverter.ConvertFromString(palette.TileBase);
        var tileInner = (Color)ColorConverter.ConvertFromString(palette.TileInnerFrame);
        var tileSelected = (Color)ColorConverter.ConvertFromString(palette.TileSelectedStroke);
        var tileText = (Color)ColorConverter.ConvertFromString(palette.TileText);
        var tileMuted = (Color)ColorConverter.ConvertFromString(palette.Muted);
        _name = tile.Name;
        _isCategory = tile.IsCategory;
        _animationsEnabled = animationsEnabled;
        var diameter = tile.Placement.Radius * 2;
        _iconSize = diameter * (double.IsFinite(iconScalePercent) ? Math.Clamp(iconScalePercent, 35, 60) : 50) / 100;
        Width = Height = diameter;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Cursor = tile.IsSelected ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand;
        Focusable = !tile.IsSelected;
        ToolTip = tile.Name;
        ToolTipService.SetInitialShowDelay(this, 350);
        ToolTipService.SetShowDuration(this, 10000);
        System.Windows.Automation.AutomationProperties.SetName(this, tile.Name);
        var accent = (Color)ColorConverter.ConvertFromString(tile.Accent);
        var strokeAccent = palette.IsLight ? Darken(accent, 0.28) : Lighten(accent, 0.34);
        var hoverStroke = palette.IsLight ? Darken(accent, 0.42) : Lighten(accent, 0.58);
        var railAccent = palette.IsLight ? Darken(accent, 0.24) : Lighten(accent, 0.42);
        var railHover = palette.IsLight ? Darken(accent, 0.38) : Lighten(accent, 0.68);
        var railPressed = palette.IsLight ? Darken(accent, 0.48) : Lighten(accent, 0.78);
        var frame = HexTileFrame.ForDiameter(diameter);
        var geometry = frame.Outline;
        // Clip the entire control so transparent corners cannot capture nearby pointer paths.
        Clip = geometry;
        var grid = new FrameworkElementFactory(typeof(Grid));
        var shape = new FrameworkElementFactory(typeof(Shapes.Path));
        shape.Name = "Hexagon";
        shape.SetValue(Shapes.Path.DataProperty, geometry);
        shape.SetValue(Shapes.Shape.FillProperty, Brush(GlassColor(tileBase, accent,
            tile.IsCategory ? palette.TileCategoryAlpha : palette.TileAppAlpha, tile.IsCategory ? 0.18 : 0.32)));
        shape.SetValue(Shapes.Shape.StrokeProperty, Brush(WithAlpha(strokeAccent, tile.IsCategory ? (byte)210 : (byte)178)));
        shape.SetValue(Shapes.Shape.StrokeThicknessProperty, tile.IsCategory ? 1.8 : 1.0);
        grid.AppendChild(shape);
        if (!tile.IsCategory)
        {
            FrameMotion = new HexTileFrameMotion(diameter);
            AddFramePath(grid, "InnerFrame", frame.InnerFrame, Brush(tileInner), 0.7);
            var fragments = new FrameworkElementFactory(typeof(Grid)) { Name = "FragmentFrame" };
            fragments.SetValue(IsHitTestVisibleProperty, false);
            fragments.SetValue(RenderTransformOriginProperty, new Point(0.5, 0.5));
            AddFramePath(fragments, "EdgeRails", frame.EdgeRails, Brush(WithAlpha(railAccent, 205)), 1.6);
            AddFramePath(fragments, "CornerBrackets", frame.CornerBrackets, Brush(WithAlpha(railAccent, 155)), 1.2);
            AddFramePath(fragments, "IndexMarks", frame.IndexMarks, Brush(WithAlpha(railAccent, 118)), 1.0);
            grid.AppendChild(fragments);
        }
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        grid.AppendChild(content);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = grid };
        foreach (var property in new[] { IsMouseOverProperty, IsKeyboardFocusedProperty })
        {
            var trigger = new Trigger { Property = property, Value = true };
            trigger.Setters.Add(new Setter(Shapes.Shape.FillProperty,
                Brush(GlassColor(tileBase, accent, palette.TileHoverAlpha, tile.IsCategory ? 0.24 : 0.42)), "Hexagon"));
            trigger.Setters.Add(new Setter(Shapes.Shape.StrokeProperty,
                tile.IsCategory ? (palette.IsLight ? Brush(hoverStroke) : Brushes.White) : Brush(hoverStroke), "Hexagon"));
            trigger.Setters.Add(new Setter(Shapes.Shape.StrokeThicknessProperty, 2.0, "Hexagon"));
            if (!tile.IsCategory)
            {
                trigger.Setters.Add(new Setter(Shapes.Shape.StrokeProperty, Brush(railHover), "EdgeRails"));
                trigger.Setters.Add(new Setter(Shapes.Shape.StrokeProperty, Brush(WithAlpha(railHover, 210)), "CornerBrackets"));
                trigger.Setters.Add(new Setter(Shapes.Shape.StrokeProperty, Brush(WithAlpha(tileInner, (byte)Math.Min(255, tileInner.A + 17))), "InnerFrame"));
            }
            template.Triggers.Add(trigger);
        }
        var pressed = new Trigger { Property = IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Shapes.Shape.FillProperty, Brush(GlassColor(tileBase, accent, palette.TilePressedAlpha, 0.23)), "Hexagon"));
        if (!tile.IsCategory)
            pressed.Setters.Add(new Setter(Shapes.Shape.StrokeProperty, Brush(railPressed), "EdgeRails"));
        template.Triggers.Add(pressed);
        var selected = new Trigger { Property = IsKeyboardSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Shapes.Shape.StrokeProperty, Brush(tileSelected), "Hexagon"));
        selected.Setters.Add(new Setter(Shapes.Shape.StrokeThicknessProperty, 3.0, "Hexagon"));
        if (!tile.IsCategory)
        {
            selected.Setters.Add(new Setter(Shapes.Shape.StrokeProperty, Brush(tileSelected), "CornerBrackets"));
            selected.Setters.Add(new Setter(Shapes.Shape.StrokeThicknessProperty, 2.0, "CornerBrackets"));
            selected.Setters.Add(new Setter(Shapes.Shape.StrokeProperty, Brush(tileSelected), "EdgeRails"));
        }
        template.Triggers.Add(selected);
        if (!tile.IsCategory)
        {
            // Status colors belong to the existing fragments and survive hover/pressed/keyboard feedback.
            foreach (var (kind, color) in new[] { (1, Color.FromRgb(93, 242, 218)), (2, Color.FromRgb(255, 178, 84)) })
            {
                var runtime = new Trigger { Property = RuntimeKindProperty, Value = kind };
                foreach (var (name, alpha, thickness) in new[] { ("EdgeRails", (byte)255, 2.4), ("CornerBrackets", (byte)235, 1.7), ("IndexMarks", (byte)225, 1.35) })
                {
                    runtime.Setters.Add(new Setter(Shapes.Shape.StrokeProperty, Brush(WithAlpha(color, alpha)), name));
                    runtime.Setters.Add(new Setter(Shapes.Shape.StrokeThicknessProperty, thickness, name));
                }
                template.Triggers.Add(runtime);
            }
        }
        Template = template;
        _iconPresenter = new ContentControl
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Content = CreateFallbackIcon(_iconSize, palette.IsLight ? tileText : Colors.White)
        };
        if (!tile.IsCategory)
        {
            Loaded += (_, _) => { _loadedForMotion = true; UpdateFrameMotion(); };
            Unloaded += (_, _) => { _loadedForMotion = false; FrameMotion!.Reset(); };
            // Application names remain in tooltips and accessibility metadata, never on the tile face.
            var face = new Grid { Width = diameter, Height = diameter, IsHitTestVisible = false };
            face.Children.Add(_iconPresenter); Content = face;
            return;
        }
        var stack = new StackPanel { Width = Math.Max(64, diameter * 0.68), IsHitTestVisible = false };
        if (!tile.IsSelected) stack.Children.Add(new Viewbox
        {
            Width = 26, Height = 26, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10),
            Child = new Shapes.Path { Data = CategorySymbol(tile.Id), Stroke = new SolidColorBrush(palette.IsLight ? Darken(accent, 0.25) : accent),
                StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round }
        });
        stack.Children.Add(new TextBlock
        {
            Text = tile.Name,
            FontSize = tile.IsSelected ? 11 : 14,
            Foreground = new SolidColorBrush(tileText),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = stack.Width
        });
        if (!string.IsNullOrEmpty(tile.Detail))
            stack.Children.Add(new TextBlock
            {
                Text = tile.Detail, FontSize = tile.IsSelected ? 9 : 10,
                Foreground = new SolidColorBrush(tileMuted),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0)
            });
        Content = new Viewbox
        {
            MaxWidth = diameter * 0.68, MaxHeight = diameter * 0.70,
            Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = stack,
            IsHitTestVisible = false
        };
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        // Assign after sealing the template so WPF cannot freeze the owner's animated transform.
        if (FrameMotion is not null && GetTemplateChild("FragmentFrame") is FrameworkElement fragments)
            fragments.RenderTransform = FrameMotion.Transform;
        UpdateFrameMotion();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsMouseOverProperty || e.Property == IsEnabledProperty ||
            e.Property == IsVisibleProperty || e.Property == VisibilityProperty)
            UpdateFrameMotion();
    }

    private void UpdateFrameMotion() => FrameMotion?.SetState(IsMouseOver && IsEnabled,
        _animationsEnabled, _loadedForMotion && IsVisible && Visibility == Visibility.Visible && IsEnabled);

    private static Color GlassColor(Color baseColor, Color accent, byte opacity, double strength) => Color.FromArgb(opacity,
        (byte)(baseColor.R + (accent.R - baseColor.R) * strength),
        (byte)(baseColor.G + (accent.G - baseColor.G) * strength),
        (byte)(baseColor.B + (accent.B - baseColor.B) * strength));

    private static void AddFramePath(FrameworkElementFactory grid, string name, Geometry geometry, Brush stroke, double thickness)
    {
        var path = new FrameworkElementFactory(typeof(Shapes.Path)) { Name = name };
        path.SetValue(Shapes.Path.DataProperty, geometry);
        path.SetValue(Shapes.Shape.StrokeProperty, stroke);
        path.SetValue(Shapes.Shape.StrokeThicknessProperty, thickness);
        path.SetValue(Shapes.Shape.StrokeLineJoinProperty, PenLineJoin.Miter);
        path.SetValue(IsHitTestVisibleProperty, false);
        grid.AppendChild(path);
    }

    private static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color Lighten(Color color, double strength) => Color.FromRgb(
        (byte)(color.R + (255 - color.R) * strength), (byte)(color.G + (255 - color.G) * strength),
        (byte)(color.B + (255 - color.B) * strength));

    private static Color Darken(Color color, double strength) => Color.FromRgb(
        (byte)(color.R * (1 - strength)), (byte)(color.G * (1 - strength)),
        (byte)(color.B * (1 - strength)));

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static Geometry CategorySymbol(string id) => Geometry.Parse(id switch
    {
        "auto:games" => "M 5,9 L 19,9 23,21 18,22 15,18 9,18 6,22 1,21 Z M 6,12 L 6,17 M 3.5,14.5 L 8.5,14.5 M 16,13 L 16,14 M 19,16 L 19,17",
        "auto:creative" or "create" => "M 4,19 L 5,14 17,2 22,7 10,19 Z M 14,5 L 19,10 M 3,23 L 22,23",
        "auto:development" or "build" => "M 8,5 L 1,12 8,19 M 17,5 L 24,12 17,19 M 14,2 L 11,22",
        "auto:office" or "focus" => "M 5,2 L 16,2 21,7 21,23 5,23 Z M 16,2 L 16,7 21,7 M 9,12 L 17,12 M 9,17 L 17,17",
        "auto:media" => "M 4,3 L 23,13 4,23 Z",
        "auto:internet" => "M 2,6 L 22,6 22,21 2,21 Z M 2,10 L 22,10 M 5,8 L 6,8 M 9,8 L 10,8",
        "system" => "M 3,5 L 23,5 M 3,13 L 23,13 M 3,21 L 23,21 M 8,2 L 8,8 M 18,10 L 18,16 M 10,18 L 10,24",
        _ => "M 2,5 L 10,5 13,8 23,8 23,22 2,22 Z"
    });

    private static Viewbox CreateFallbackIcon(double size, Color? strokeColor = null)
    {
        // A neutral application symbol also works for unknown files without displaying their names.
        var drawing = new Canvas { Width = 32, Height = 32 };
        drawing.Children.Add(new Shapes.Path
        {
            Data = Geometry.Parse("M 3,5 L 29,5 29,27 3,27 Z M 3,11 L 29,11 M 8,8 L 10,8 M 13,8 L 15,8"),
            Stroke = Brush(strokeColor ?? Colors.White), StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round,
            Opacity = 0.9
        });
        return new Viewbox { Width = size * 0.78, Height = size * 0.78, Child = drawing };
    }
}
