using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    private readonly Dictionary<string, HexTileButton> _recentButtons = [];
    private readonly Dictionary<string, Button> _recentNumberButtons = [];
    private CancellationTokenSource? _recentIconLoading;
    private long _sceneTransitionUntil;
    private long _recentPresentationGeneration, _recentScrollRevision;

    private bool CanUseRecentApplications => !_allowClose && !_busy && !IsOverlayEntrancePending && !HasTilePress && _drag is null &&
        !_dialogOpen && ScreenLocked?.Invoke() != true && Environment.TickCount64 >= _sceneTransitionUntil &&
        _viewModel.CanActivateRecentApplications && _viewModel.Session.Stage != LauncherStage.Hidden;

    private void RefreshRecentApplications()
    {
        var offset = RecentApplicationsScroller.HorizontalOffset;
        var generation = ++_recentPresentationGeneration;
        var scrollRevision = _recentScrollRevision;
        _recentIconLoading?.Cancel();
        _recentIconLoading?.Dispose();
        _recentIconLoading = new CancellationTokenSource();
        RecentApplicationsPanel.Children.Clear();
        _recentButtons.Clear();
        _recentNumberButtons.Clear();
        RecentRail.Margin = new Thickness(_viewModel.MediaRailWidth + 24, 4, 24, 0);
        UpdateRecentSceneClip();
        RecentEmptyText.Visibility = _viewModel.HasRecentApplications ? Visibility.Collapsed : Visibility.Visible;
        var diameter = _viewModel.RecentTileDiameter;
        var radius = diameter / 2;
        for (var slot = 0; slot < RecentApplicationsPolicy.MaximumVisibleCount; slot++)
        {
            var cell = new Grid { Width = _viewModel.RecentCellWidth, Height = _viewModel.RecentRailHeight };
            System.Windows.Automation.AutomationProperties.SetAutomationId(cell, "recent-slot:" + slot);
            RecentApplicationsPanel.Children.Add(cell);
            var entry = _viewModel.RecentApplications.ElementAtOrDefault(slot);
            var number = new Button
            {
                Style = (Style)FindResource("RecentNumberButtonStyle"), Content = RecentApplicationsPolicy.ShortcutLabel(slot),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
                IsEnabled = entry is not null
            };
            if (entry is null)
            {
                cell.IsHitTestVisible = false;
                System.Windows.Automation.AutomationProperties.SetName(cell, $"最近使用第 {slot + 1} 格，空位");
                cell.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = HexTileFrame.ForDiameter(diameter).Outline, Width = diameter, Height = diameter,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                    Stroke = new SolidColorBrush(Color.FromArgb(38, 109, 154, 175)), StrokeThickness = 1,
                    Fill = new SolidColorBrush(Color.FromArgb(12, 18, 39, 58)), IsHitTestVisible = false
                });
                System.Windows.Automation.AutomationProperties.SetName(number, $"最近使用 {number.Content}，空位");
                System.Windows.Automation.AutomationProperties.SetAutomationId(number, "recent-empty-number:" + slot);
                cell.Children.Add(number);
                continue;
            }
            // This presentation has no saved scene coordinates and never enters layout dragging.
            var face = entry.Tile with { Placement = new(entry.Id, new(radius, radius), radius) };
            var button = new HexTileButton(face, _animationsEnabled, _viewModel.ApplicationIconScalePercent,
                _viewModel.ActiveSkin.Palette)
            {
                Tag = entry.Tile, Focusable = false, VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            button.SetRuntimePresence(_viewModel.RuntimePresence.GetValueOrDefault(entry.Id), _viewModel.RuntimeDescription(entry.Id));
            UpdateRecentTooltip(button, entry);
            button.Click += async (_, _) => await ActivateRecentByIdAsync(entry.Id);
            cell.Children.Add(button);
            number.Tag = entry.Tile;
            number.Click += async (_, _) => await ActivateRecentByIdAsync(entry.Id);
            System.Windows.Automation.AutomationProperties.SetName(number, entry.Name);
            System.Windows.Automation.AutomationProperties.SetAutomationId(number, "recent-number:" + entry.Id);
            UpdateRecentTooltip(number, entry);
            cell.Children.Add(number);
            _recentButtons[entry.Id] = button;
            _recentNumberButtons[entry.Id] = number;
            if (_icons is not null || _viewModel.GetCustomIconPath(entry.Id) is not null)
                LoadIconAsync(button, entry.Id, entry.Item.Target, _recentIconLoading.Token);
        }
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_allowClose || generation != _recentPresentationGeneration) return;
            if (scrollRevision == _recentScrollRevision) RecentApplicationsScroller.ScrollToHorizontalOffset(offset);
            UpdateRecentScrollButtons();
        }));
    }

    private void RecentScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateRecentScrollButtons();

    private void UpdateRecentScrollButtons()
    {
        if (RecentPreviousButton is null || RecentNextButton is null) return;
        var overflow = RecentApplicationsScroller.ScrollableWidth > 0.5;
        RecentPreviousButton.Visibility = RecentNextButton.Visibility = overflow ? Visibility.Visible : Visibility.Hidden;
        RecentPreviousButton.IsEnabled = overflow && RecentApplicationsScroller.HorizontalOffset > 0.5;
        RecentNextButton.IsEnabled = overflow && RecentApplicationsScroller.HorizontalOffset < RecentApplicationsScroller.ScrollableWidth - 0.5;
    }

    private void ScrollRecentPreviousClicked(object sender, RoutedEventArgs e) => ScrollRecent(-1);
    private void ScrollRecentNextClicked(object sender, RoutedEventArgs e) => ScrollRecent(1);

    private void ScrollRecent(int direction)
    {
        if (!CanUseRecentApplications) return;
        ++_recentScrollRevision;
        RecentApplicationsScroller.ScrollToHorizontalOffset(RecentApplicationsScroller.HorizontalOffset + direction * _viewModel.RecentCellWidth);
    }

    private void RecentMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!CanUseRecentApplications) return;
        // The reserved row owns its wheel; it must not scroll the scene underneath.
        e.Handled = true;
        if (e.Delta != 0) ScrollRecent(e.Delta > 0 ? -1 : 1);
    }

    private async Task ActivateRecentByIdAsync(string itemId)
    {
        if (!CanUseRecentApplications) return;
        CancelHover();
        if (_viewModel.IsDemo) { _viewModel.Status = "这是布局演示项目，请在正式模式中导入应用。"; return; }
        await _viewModel.ActivateRecentApplicationAsync(itemId);
    }

    private void UpdateRecentSceneClip()
    {
        var inset = _viewModel.RecentTopInset;
        SceneScroller.Clip = new RectangleGeometry(new Rect(0, inset, SceneScroller.ActualWidth,
            Math.Max(0, SceneScroller.ActualHeight - inset)));
    }

    private void UpdateRecentRuntimePresence()
    {
        foreach (var entry in _viewModel.RecentApplications)
            if (_recentButtons.TryGetValue(entry.Id, out var button))
            {
                button.SetRuntimePresence(_viewModel.RuntimePresence.GetValueOrDefault(entry.Id), _viewModel.RuntimeDescription(entry.Id));
                UpdateRecentTooltip(button, entry);
                if (_recentNumberButtons.TryGetValue(entry.Id, out var number)) UpdateRecentTooltip(number, entry);
            }
    }

    private void UpdateRecentTooltip(Button button, RecentApplicationEntry entry)
    {
        var digit = entry.Slot == 9 ? 0u : (uint)entry.Slot + 1;
        var mainOccupied = _viewModel.Settings.SceneShortcuts.Match(0x30 + digit, 0) is not null;
        var padOccupied = _viewModel.Settings.SceneShortcuts.Match(0x60 + digit, 0) is not null;
        var shortcut = mainOccupied && padOccupied ? "该数字由现有自定义快捷键占用，可在快捷键设置中调整。"
            : mainOccupied ? "主键盘数字已被原快捷键占用；可用小键盘数字或点击打开。"
            : padOccupied ? "小键盘数字已被原快捷键占用；可用主键盘数字或点击打开。"
            : $"按 {entry.NumberLabel} 打开";
        button.ToolTip = $"{entry.Name}\n{entry.Category.Name} · {shortcut}\n{_viewModel.RuntimeDescription(entry.Id)}";
        System.Windows.Automation.AutomationProperties.SetHelpText(button, shortcut + " " + _viewModel.RuntimeDescription(entry.Id));
        if (button is HexTileButton) System.Windows.Automation.AutomationProperties.SetAutomationId(button, "recent:" + entry.Id);
    }

    internal async Task<bool> TryActivateRecentByKeyAsync(Key key, ModifierKeys modifiers, bool isRepeat,
        DependencyObject? source = null)
    {
        var virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (ShortcutConfiguration.RecentApplicationIndex(virtualKey, Modifiers(modifiers)) is not { } index ||
            _viewModel.Settings.SceneShortcuts.Match(virtualKey, Modifiers(modifiers)) is not null ||
            IsTextEditingSource(source) || !CanUseRecentApplications) return false;
        // Consume repeats and empty slots without launching a different application or scene command.
        if (isRepeat || _heldSceneActivationKey == virtualKey || index >= _viewModel.RecentApplications.Count) return true;
        _heldSceneActivationKey = virtualKey;
        OwnKeyboardScene();
        if (_viewModel.IsDemo) { _viewModel.Status = "这是布局演示项目，请在正式模式中导入应用。"; return true; }
        await _viewModel.ActivateRecentApplicationAsync(index);
        return true;
    }

    private static bool IsTextEditingSource(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is TextBoxBase or PasswordBox || source is ComboBox { IsEditable: true }) return true;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private void DisposeRecentApplications()
    {
        ++_recentPresentationGeneration;
        _recentIconLoading?.Cancel();
        _recentIconLoading?.Dispose();
        _recentIconLoading = null;
        RecentApplicationsPanel.Children.Clear();
        _recentButtons.Clear();
        _recentNumberButtons.Clear();
    }
}
