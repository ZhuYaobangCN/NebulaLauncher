using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NebulaLauncher.App.Widgets;

/// <summary>Scoped form styling for widget parameters; ordinary launcher settings retain their own theme.</summary>
internal static class WidgetEditorStyles
{
    internal static Style TextBox { get; } = CreateTextBoxStyle();
    internal static Style PasswordBox { get; } = CreatePasswordBoxStyle();
    internal static Style CheckBox { get; } = CreateCheckBoxStyle();

    private static Style CreateTextBoxStyle()
    {
        var style = new Style(typeof(TextBox));
        style.Setters.Add(new Setter(Control.FontFamilyProperty, new FontFamily("Segoe UI, Microsoft YaHei UI")));
        style.Setters.Add(new Setter(Control.FontSizeProperty, 13d));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Brush("#E1EBEF")));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brush("#15212A")));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brush("#3B535D")));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 8, 10, 8)));
        style.Setters.Add(new Setter(System.Windows.Controls.TextBox.CaretBrushProperty, Brush("#92C5C8")));
        style.Setters.Add(new Setter(System.Windows.Controls.TextBox.SelectionBrushProperty, Brush("#3E666D")));
        var template = new ControlTemplate(typeof(TextBox));
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        frame.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        frame.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        frame.AppendChild(host); template.VisualTree = frame;
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
        focus.Setters.Add(new Setter(Control.BorderBrushProperty, Brush("#8ABEC2"))); style.Triggers.Add(focus);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, .5)); style.Triggers.Add(disabled);
        style.Seal(); return style;
    }

    private static Style CreatePasswordBoxStyle()
    {
        var style = new Style(typeof(PasswordBox));
        style.Setters.Add(new Setter(Control.FontFamilyProperty, new FontFamily("Segoe UI, Microsoft YaHei UI")));
        style.Setters.Add(new Setter(Control.FontSizeProperty, 13d));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Brush("#E1EBEF")));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brush("#15212A")));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brush("#3B535D")));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 8, 10, 8)));
        style.Setters.Add(new Setter(System.Windows.Controls.PasswordBox.CaretBrushProperty, Brush("#92C5C8")));
        style.Setters.Add(new Setter(System.Windows.Controls.PasswordBox.SelectionBrushProperty, Brush("#3E666D")));
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
        focus.Setters.Add(new Setter(Control.BorderBrushProperty, Brush("#8ABEC2"))); style.Triggers.Add(focus);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, .5)); style.Triggers.Add(disabled);
        style.Seal(); return style;
    }

    private static Style CreateCheckBoxStyle()
    {
        var style = new Style(typeof(CheckBox));
        style.Setters.Add(new Setter(Control.FontFamilyProperty, new FontFamily("Segoe UI, Microsoft YaHei UI")));
        style.Setters.Add(new Setter(Control.FontSizeProperty, 12d));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Brush("#D3E1E6")));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 8, 0, 4)));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty, System.Windows.Input.Cursors.Hand));
        var template = new ControlTemplate(typeof(CheckBox));
        var panel = new FrameworkElementFactory(typeof(DockPanel));
        var box = new FrameworkElementFactory(typeof(Border), "CheckBoxFrame");
        box.SetValue(FrameworkElement.WidthProperty, 15d);
        box.SetValue(FrameworkElement.HeightProperty, 15d);
        box.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
        box.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        box.SetValue(Border.BackgroundProperty, Brush("#15212A"));
        box.SetValue(Border.BorderBrushProperty, Brush("#3B535D"));
        box.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        var mark = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path), "CheckMark");
        mark.SetValue(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M 2,6 L 5,9 L 11,3"));
        mark.SetValue(System.Windows.Shapes.Shape.StrokeProperty, Brush("#8ABEC2"));
        mark.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 1.6);
        mark.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        box.AppendChild(mark);
        panel.AppendChild(box);
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        panel.AppendChild(content);
        template.VisualTree = panel;
        var isChecked = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
        isChecked.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "CheckMark"));
        isChecked.Setters.Add(new Setter(Border.BorderBrushProperty, Brush("#527A83"), "CheckBoxFrame"));
        template.Triggers.Add(isChecked);
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, Brush("#8ABEC2"), "CheckBoxFrame"));
        template.Triggers.Add(focus);
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Seal(); return style;
    }

    private static SolidColorBrush Brush(string color)
    { var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); brush.Freeze(); return brush; }
}
