using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Plugins;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Core.Plugins;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    public void ConfigureWidgets(
        DesktopWidgetController controller,
        Func<DesktopWidgetKind, bool, Task<bool>>? toggleDesktop = null,
        ExternalPluginController? externalPlugins = null,
        Func<ExternalPluginManifest, bool>? confirmPermissions = null,
        Func<ExternalPluginManifest, bool>? confirmUninstall = null)
    {
        if (WidgetLibraryContent.Content is WidgetLibraryControl previous) previous.Dispose();
        var library = new WidgetLibraryControl(
            controller,
            _viewModel,
            toggleDesktop,
            () => _busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true,
            externalPlugins,
            externalPlugins is null ? null : () => ImportExternalPluginAsync(externalPlugins),
            externalPlugins is null ? null : () => OpenExternalPluginsFolder(externalPlugins),
            confirmPermissions ?? (externalPlugins is null ? null : ConfirmExternalPluginPermissions),
            confirmUninstall ?? (externalPlugins is null ? null : ConfirmExternalPluginUninstall));
        library.SetPanelActive(_viewModel.IsWidgetLibraryOpen);
        WidgetLibraryContent.Content = library;
        CloseWidgetLibraryButton.Style = WidgetActionStyles.Quiet;
    }

    private async Task ImportExternalPluginAsync(ExternalPluginController externalPlugins)
    {
        if (_viewModel.IsDemo)
        {
            _viewModel.Status = "演示模式不支持导入外部插件。";
            return;
        }
        if (_nativeDialogOpen || _busy) return;
        _nativeDialogOpen = true;
        string? selectedPath = null;
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "导入 Nebula 外部插件包（无需重装主程序）",
                Filter = "Nebula 插件包或清单|*.zip;manifest.json|ZIP 插件包|*.zip|插件清单|manifest.json"
            };
            if (dialog.ShowDialog(this) == true) selectedPath = dialog.FileName;
        }
        finally
        {
            _nativeDialogOpen = false;
            UpdateInputScope();
        }
        if (string.IsNullOrWhiteSpace(selectedPath)) return;

        ExternalPluginImportPreview preview;
        try
        {
            preview = externalPlugins.InspectPackage(selectedPath);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException("插件包校验失败：" + exception.Message, exception);
        }

        var actionWord = preview.IsUpgrade ? "更新并启用" : "导入并启用";
        var permissions = string.Join("\n• ", preview.Manifest.Permissions.DescribePermissions());
        var message =
            $"即将{actionWord}外部插件：{preview.Manifest.Name} (v{preview.Manifest.Version})\n" +
            $"标识：{preview.Manifest.Id}\n\n" +
            $"该插件声明了以下权限：\n• {permissions}\n\n" +
            "确认允许上述权限并立即装配吗？（随时可在组件装配中关闭或卸载，无需重装主程序）";

        _nativeDialogOpen = true;
        bool approved;
        try
        {
            approved = MessageBox.Show(this, message, "确认外部插件权限", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
        }
        finally
        {
            _nativeDialogOpen = false;
            UpdateInputScope();
        }
        if (!approved) return;

        if (await externalPlugins.ImportAndEnableAsync(selectedPath, enableAfterImport: true))
            _viewModel.Status = $"已装配外部插件「{preview.Manifest.Name}」，无需重装主程序。";
    }

    private bool ConfirmExternalPluginPermissions(ExternalPluginManifest manifest)
    {
        if (_nativeDialogOpen) return false;
        var permissions = string.Join("\n• ", manifest.Permissions.DescribePermissions());
        var message =
            $"外部插件「{manifest.Name}」(v{manifest.Version}) 请求以下权限：\n• {permissions}\n\n" +
            "确认允许并启用该插件吗？";
        _nativeDialogOpen = true;
        try
        {
            return MessageBox.Show(this, message, "确认外部插件权限", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
        }
        finally
        {
            _nativeDialogOpen = false;
            UpdateInputScope();
        }
    }

    private bool ConfirmExternalPluginUninstall(ExternalPluginManifest manifest)
    {
        if (_nativeDialogOpen) return false;
        var message = $"确定卸载外部插件「{manifest.Name}」吗？\n\n将从本地插件目录移除该插件并清除已保存密钥（不会影响主程序或其他插件）。";
        _nativeDialogOpen = true;
        try
        {
            return MessageBox.Show(this, message, "卸载外部插件", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
        }
        finally
        {
            _nativeDialogOpen = false;
            UpdateInputScope();
        }
    }

    private void OpenExternalPluginsFolder(ExternalPluginController externalPlugins)
    {
        var root = externalPlugins.PluginsRootDirectory;
        if (string.IsNullOrWhiteSpace(root))
        {
            _viewModel.Status = "演示模式没有本地外部插件目录。";
            return;
        }
        Directory.CreateDirectory(root);
        Process.Start(new ProcessStartInfo { FileName = root, UseShellExecute = true });
    }

    private void RefreshWidgetLibraryState()
    {
        if (WidgetLibraryContent.Content is WidgetLibraryControl library)
            library.SetPanelActive(_viewModel.IsWidgetLibraryOpen);
    }

    private void DisposeWidgetLibrary()
    {
        if (WidgetLibraryContent.Content is WidgetLibraryControl library) library.Dispose();
    }

    private void WidgetsClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || _drag is not null || HasTilePress || ScreenLocked?.Invoke() == true || WidgetLibraryContent.Content is null) return;
        _viewModel.OpenWidgetLibrary();
    }

    private void CloseWidgetsClicked(object sender, RoutedEventArgs e) => _viewModel.CloseWidgetLibrary();

    private async void EnableNetworkComponentClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true) return;
        await _viewModel.SetOptionalComponentEnabledAsync(OptionalLauncherComponent.NetworkRules, true);
    }

    private async void EnableInputComponentClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true) return;
        await _viewModel.SetOptionalComponentEnabledAsync(OptionalLauncherComponent.InputMethodRules, true);
    }
}
