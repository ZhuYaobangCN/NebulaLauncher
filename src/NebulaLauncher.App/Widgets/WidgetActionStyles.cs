using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace NebulaLauncher.App.Widgets;

/// <summary>Local instrument-panel actions, shared by widget faces and their editors.</summary>
internal static class WidgetActionStyles
{
    internal static Style Quiet { get; } = Create(primary: false, icon: false);
    internal static Style Primary { get; } = Create(primary: true, icon: false);
    internal static Style Icon { get; } = Create(primary: false, icon: true);

    private static Style Create(bool primary, bool icon)
    {
        var style = new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.BackgroundProperty, icon ? Brushes.Transparent : Brush(primary ? "#294A52" : "#14222C")));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, icon ? Brushes.Transparent : Brush(primary ? "#527A83" : "#3C5260")));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Brush(primary ? "#E4F2F3" : "#A9BDC6")));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty, System.Windows.Input.Cursors.Hand));
        if (!icon)
        {
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 7, 10, 7)));
            style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 30d));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 12d));
        }
        var template = new ControlTemplate(typeof(Button));
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(0));
        frame.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        frame.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        frame.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        frame.AppendChild(presenter); template.VisualTree = frame;
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, Brush(primary ? "#355E68" : "#2187B9C3")));
        hover.Setters.Add(new Setter(Control.ForegroundProperty, Brush("#EBF2F4"))); style.Triggers.Add(hover);
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Control.BorderBrushProperty, Brush("#8DBDC4"))); style.Triggers.Add(focus);
        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Control.BackgroundProperty, Brush(primary ? "#203B43" : "#3887B9C3"))); style.Triggers.Add(pressed);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, .4)); style.Triggers.Add(disabled);
        return style;
    }

    private static SolidColorBrush Brush(string hex)
    { var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); brush.Freeze(); return brush; }
}
