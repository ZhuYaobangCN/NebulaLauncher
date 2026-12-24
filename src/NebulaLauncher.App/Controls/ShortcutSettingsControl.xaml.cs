using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.Controls;

public partial class ShortcutSettingsControl : UserControl, IDisposable
{
    private string? _recordingId, _selectedId;
    private MainViewModel? _model;
    private MainViewModel? _suppressedModel;
    private uint? _recordedKey;
    private long _recordingGeneration;
    private long _editorGeneration;
    private bool _widgetDirty;
    private bool _disposed;
    private ShortcutSettingRow? _widgetDraft;
    public string? WidgetShortcutId { get; private set; }
    public bool IsRecording => _recordingId is not null || _recordedKey is not null;
    public ShortcutSettingsControl()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachModel();
        Loaded += (_, _) => { AttachModel(); if (ActionChoices.SelectedIndex < 0) ActionChoices.SelectedIndex = 0; };
        Unloaded += (_, _) => { _editorGeneration++; StopRecording(); if (_model is not null) _model.PropertyChanged -= ModelChanged; _model = null; };
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopRecording(); };
    }
    private void AttachModel()
    {
        if (_disposed) return;
        if (!ReferenceEquals(_model, DataContext)) { _editorGeneration++; StopRecording(); _widgetDirty = false; _widgetDraft = null; }
        if (_model is not null) _model.PropertyChanged -= ModelChanged;
        _model = DataContext as MainViewModel;
        if (_model is not null) _model.PropertyChanged += ModelChanged;
        RefreshWidgetDraft(); UpdateClearState();
    }
    /// <summary>Uses a local, single-widget draft while retaining the shared recorder and native apply transaction.</summary>
    public void ConfigureForWidget(string id)
    {
        if (id is not ("timer-widget" or "date-widget" or "system-status-widget" or "audio-spectrum-widget" or "ai-usage-widget" or "flip" or "lock"))
            throw new ArgumentException("不支持的小组件快捷键。", nameof(id));
        StopRecording(); _editorGeneration++; WidgetShortcutId = id; _selectedId = id;
        _widgetDirty = false; _widgetDraft = null;
        EditorHeading.Text = "启动快捷键";
        EditorDescription.Visibility = ActionChoices.Visibility = ResetButton.Visibility = Visibility.Collapsed;
        ApplyButton.Content = "保存";
        EditorHeading.FontSize = 14;
        RecordButton.Style = ClearButton.Style = WidgetActionStyles.Quiet;
        ApplyButton.Style = WidgetActionStyles.Primary;
        ShortcutValueFrame.CornerRadius = new(0);
        ShortcutValueFrame.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 35, 44));
        ShortcutValueFrame.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(52, 77, 86));
        ShortcutValueFrame.BorderThickness = new(0, 0, 0, 1);
        BindingOperations.ClearBinding(ActionChoices, ItemsControl.ItemsSourceProperty);
        BindingOperations.ClearBinding(ShortcutStatusText, TextBlock.TextProperty);
        SetWidgetStatus(null); RefreshWidgetDraft();
    }
    private void RefreshWidgetDraft()
    {
        if (WidgetShortcutId is not { } id || _model is null || _disposed) return;
        if (!_widgetDirty || _widgetDraft is null) _widgetDraft = _model.GetWidgetShortcut(id);
        ActionChoices.ItemsSource = new[] { _widgetDraft };
        ActionChoices.SelectedValue = id;
        UpdateClearState();
    }
    private void SetWidgetStatus(string? status)
    {
        if (WidgetShortcutId is null) return;
        ShortcutStatusText.Text = status ?? "";
        ShortcutStatusText.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;
    }
    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.PropertyName == nameof(MainViewModel.ShortcutRows) && WidgetShortcutId is not null) RefreshWidgetDraft();
        else if (e.PropertyName == nameof(MainViewModel.ShortcutRows))
            Dispatcher.BeginInvoke(new Action(() => { ActionChoices.SelectedValue = _selectedId ?? "launcher"; UpdateClearState(); }));
        if ((e.PropertyName is nameof(MainViewModel.IsSettingsOpen) or nameof(MainViewModel.IsWidgetLibraryOpen)) &&
            _model?.IsSettingsOpen != true && _model?.IsWidgetLibraryOpen != true) StopRecording();
        if (e.PropertyName is nameof(MainViewModel.CanApplyShortcuts) or nameof(MainViewModel.IsSavingShortcuts) or nameof(MainViewModel.IsRecordingShortcut)) UpdateClearState();
    }
    private void ActionChanged(object sender, SelectionChangedEventArgs e)
    { if (ActionChoices.SelectedItem is ShortcutSettingRow row) _selectedId = row.Id; UpdateClearState(); }

    private void UpdateClearState()
    {
        if (ClearButton is null) return;
        var row = ActionChoices.SelectedItem as ShortcutSettingRow;
        ClearButton.IsEnabled = _model?.CanApplyShortcuts == true && row?.CanClear == true && !IsRecording;
        ShortcutHint.Text = row?.Hint ?? "";
        if (WidgetShortcutId == "lock" && _model is not null)
        {
            var unlock = row?.Gesture ?? _model.Settings.ScreenLockHotkey;
            var pending = !ShortcutConfiguration.Same(unlock, _model.Settings.ScreenLockHotkey);
            ShortcutHint.Text = (pending ? "保存后解锁：" : "解锁：") + unlock + "；清空仅停用快捷键启动。";
        }
        ShortcutHint.Visibility = string.IsNullOrEmpty(ShortcutHint.Text) ? Visibility.Collapsed : Visibility.Visible;
    }
    private void RecordClicked(object sender, RoutedEventArgs e)
    {
        if (_model?.CanApplyShortcuts != true || ActionChoices.SelectedItem is not ShortcutSettingRow row) return;
        StopRecording();
        _recordingGeneration++;
        _recordingId = row.Id; _recordedKey = null;
        _suppressedModel = _model; _model.IsRecordingShortcut = true;
        RecordingHint.Text = "正在录入：按下组合键；Esc 取消录入。";
        RecordingHint.Visibility = Visibility.Visible;
        UpdateClearState();
        Focus();
    }
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!IsRecording) { base.OnPreviewKeyDown(e); return; }
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_recordedKey is not null) return;
        if (key == Key.Escape) { StopRecording(); return; }
        if (e.IsRepeat || key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
        var id = _recordingId!;
        var gesture = new HotkeyGesture(MainWindow.Modifiers(Keyboard.Modifiers), (uint)KeyInterop.VirtualKeyFromKey(key));
        _recordingId = null; _recordedKey = gesture.VirtualKey;
        if (WidgetShortcutId is not null)
        {
            _widgetDraft = (_widgetDraft ?? _model!.GetWidgetShortcut(id)) with { Gesture = gesture };
            _widgetDirty = true; SetWidgetStatus(null); RefreshWidgetDraft();
        }
        else _model?.SetShortcutDraft(id, gesture);
        // WM_HOTKEY is queued independently from WPF input. Keep global actions suspended
        // until this key is released and the dispatcher drains the current input messages.
        RecordingHint.Text = WidgetShortcutId is null ? "按键已录入，请松开按键，再点击“应用快捷键”。" : "请松开按键，再保存。";
    }
    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        if (_recordedKey == MainWindow.VirtualKey(e)) { e.Handled = true; StopRecording(); return; }
        base.OnPreviewKeyUp(e);
    }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        if (IsRecording && !IsKeyboardFocusWithin) StopRecording();
    }
    private void StopRecording()
    {
        _recordingId = null; _recordedKey = null; RecordingHint.Visibility = Visibility.Collapsed;
        UpdateClearState();
        if (_suppressedModel is not { } owner) return;
        var generation = ++_recordingGeneration;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (ReferenceEquals(_suppressedModel, owner) && generation != _recordingGeneration) return;
            owner.IsRecordingShortcut = false;
            if (ReferenceEquals(_suppressedModel, owner)) _suppressedModel = null;
        }));
    }
    private async void ApplyClicked(object sender, RoutedEventArgs e)
    {
        StopRecording();
        if (_model is null || _disposed) return;
        if (WidgetShortcutId is not { } id) { await _model.ApplyShortcutDraftsAsync(); return; }
        var generation = _editorGeneration;
        var success = await _model.ApplyWidgetShortcutAsync(id, _widgetDraft?.Gesture);
        if (_disposed || generation != _editorGeneration) return;
        if (success) { _widgetDirty = false; _widgetDraft = null; RefreshWidgetDraft(); SetWidgetStatus(null); }
        else SetWidgetStatus(_model.ShortcutStatus);
    }
    private void ResetClicked(object sender, RoutedEventArgs e)
    { if (WidgetShortcutId is not null) return; StopRecording(); _model?.ResetShortcutDrafts(); }
    private void ClearClicked(object sender, RoutedEventArgs e)
    {
        if (_model?.CanApplyShortcuts != true || ActionChoices.SelectedItem is not ShortcutSettingRow { CanClear: true } row) return;
        StopRecording();
        if (WidgetShortcutId is not null)
        {
            _widgetDraft = row with { Gesture = null }; _widgetDirty = true;
            SetWidgetStatus(null); RefreshWidgetDraft();
        }
        else _model.ClearShortcutDraft(row.Id);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _editorGeneration++; StopRecording();
        if (_model is not null) _model.PropertyChanged -= ModelChanged;
        _model = null; _widgetDraft = null;
    }
}
