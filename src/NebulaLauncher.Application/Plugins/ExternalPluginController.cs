using NebulaLauncher.Core.Plugins;

namespace NebulaLauncher.Application.Plugins;

public sealed class ExternalPluginController
{
    private readonly IExternalPluginStore _store;
    private readonly Func<IReadOnlyList<ExternalPluginInstanceState>, Task> _save;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<InstalledExternalPlugin> _installed = [];
    private readonly List<ExternalPluginInstanceState> _states = [];
    private readonly List<string> _warnings = [];

    public ExternalPluginController(
        IExternalPluginStore store,
        IReadOnlyList<ExternalPluginInstanceState> initialStates,
        Func<IReadOnlyList<ExternalPluginInstanceState>, Task> save)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(save);
        _store = store;
        _save = save;
        foreach (var state in initialStates ?? [])
        {
            if (state is null || !ExternalPluginValidator.IsValidId(state.PluginId)) continue;
            if (_states.Any(existing => string.Equals(existing.PluginId, state.PluginId, StringComparison.Ordinal))) continue;
            _states.Add(state);
        }
        ReloadFromDiskInternal();
    }

    public string PluginsRootDirectory => _store.PluginsRootDirectory;
    public IReadOnlyList<InstalledExternalPlugin> Installed => _installed.AsReadOnly();
    public IReadOnlyList<ExternalPluginInstanceState> States => _states.AsReadOnly();
    public IReadOnlyList<string> DiscoveryWarnings => _warnings.AsReadOnly();
    public bool IsSaving { get; private set; }
    public string? Error { get; private set; }
    public long ScriptReloadVersion { get; private set; }

    public event EventHandler? Changed;

    public InstalledExternalPlugin? FindInstalled(string pluginId) =>
        _installed.FirstOrDefault(item => string.Equals(item.Manifest.Id, pluginId, StringComparison.Ordinal));

    public ExternalPluginInstanceState? FindState(string pluginId) =>
        _states.FirstOrDefault(item => string.Equals(item.PluginId, pluginId, StringComparison.Ordinal));

    public bool IsEnabled(string pluginId) => FindState(pluginId)?.IsVisible == true && FindInstalled(pluginId) is not null;

    public bool HasEnabledPlugins => _installed.Any(plugin => FindState(plugin.Manifest.Id)?.IsVisible == true);

    public bool ReplacesBuiltIn(string builtInKindName) => _installed.Any(plugin =>
        string.Equals(plugin.Manifest.ReplacesBuiltInKind, builtInKindName, StringComparison.OrdinalIgnoreCase));

    public bool RequiresPermissionApproval(string pluginId)
    {
        var plugin = FindInstalled(pluginId);
        if (plugin is null || plugin.Manifest.Permissions.IsEmpty) return false;
        var state = FindState(pluginId);
        return !string.Equals(state?.ApprovedPermissionFingerprint, plugin.PermissionFingerprint, StringComparison.Ordinal);
    }

    public ExternalPluginImportPreview InspectPackage(string sourcePath) => _store.InspectPackage(sourcePath);

    public void ReloadFromDisk()
    {
        ReloadFromDiskInternal();
        ScriptReloadVersion++;
        Error = null;
        NotifyChanged();
    }

    public async Task<bool> ImportAndEnableAsync(string sourcePath, bool enableAfterImport = true)
    {
        await _gate.WaitAsync();
        IsSaving = true; Error = null;
        NotifyChanged();
        try
        {
            var imported = _store.ImportPackage(sourcePath);
            ReloadFromDiskInternal();
            ScriptReloadVersion++;
            var nextStates = _states.ToList();
            var index = nextStates.FindIndex(item => string.Equals(item.PluginId, imported.Manifest.Id, StringComparison.Ordinal));
            var updated = index >= 0
                ? nextStates[index] with
                {
                    IsVisible = enableAfterImport || nextStates[index].IsVisible,
                    ApprovedPermissionFingerprint = imported.PermissionFingerprint
                }
                : CreateDefaultState(imported, isVisible: enableAfterImport, approved: true);
            if (index >= 0) nextStates[index] = updated; else nextStates.Add(updated);
            await _save(nextStates.AsReadOnly());
            _states.Clear();
            _states.AddRange(nextStates);
            return true;
        }
        catch (Exception exception)
        {
            Error = "导入外部插件失败：" + exception.Message;
            return false;
        }
        finally
        {
            IsSaving = false;
            _gate.Release();
            NotifyChanged();
        }
    }

    public async Task<bool> SetEnabledAsync(string pluginId, bool enabled, bool approvePermissions = false)
    {
        await _gate.WaitAsync();
        IsSaving = true; Error = null;
        NotifyChanged();
        try
        {
            var plugin = FindInstalled(pluginId) ?? throw new InvalidOperationException("未找到对应的外部插件。");
            var nextStates = _states.ToList();
            var index = nextStates.FindIndex(item => string.Equals(item.PluginId, pluginId, StringComparison.Ordinal));
            var current = index >= 0 ? nextStates[index] : CreateDefaultState(plugin, isVisible: false, approved: false);
            var approvedFingerprint = approvePermissions ? plugin.PermissionFingerprint : current.ApprovedPermissionFingerprint;
            if (enabled && !plugin.Manifest.Permissions.IsEmpty &&
                !string.Equals(approvedFingerprint, plugin.PermissionFingerprint, StringComparison.Ordinal))
                throw new InvalidOperationException("该插件请求的权限尚未获得确认。");
            var updated = current with { IsVisible = enabled, ApprovedPermissionFingerprint = approvedFingerprint };
            updated.Validate();
            if (index >= 0) nextStates[index] = updated; else nextStates.Add(updated);
            await _save(nextStates.AsReadOnly());
            _states.Clear();
            _states.AddRange(nextStates);
            return true;
        }
        catch (Exception exception)
        {
            Error = "外部插件状态未保存：" + exception.Message;
            return false;
        }
        finally
        {
            IsSaving = false;
            _gate.Release();
            NotifyChanged();
        }
    }

    public async Task<bool> UpdateStateAsync(string pluginId, Func<ExternalPluginInstanceState, ExternalPluginInstanceState> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        await _gate.WaitAsync();
        IsSaving = true; Error = null;
        NotifyChanged();
        try
        {
            var plugin = FindInstalled(pluginId) ?? throw new InvalidOperationException("未找到对应的外部插件。");
            var nextStates = _states.ToList();
            var index = nextStates.FindIndex(item => string.Equals(item.PluginId, pluginId, StringComparison.Ordinal));
            var current = index >= 0 ? nextStates[index] : CreateDefaultState(plugin, isVisible: false, approved: false);
            var updated = transform(current);
            if (!string.Equals(updated.PluginId, pluginId, StringComparison.Ordinal))
                throw new InvalidOperationException("不能更改外部插件标识。");
            updated.Validate();
            if (index >= 0) nextStates[index] = updated; else nextStates.Add(updated);
            await _save(nextStates.AsReadOnly());
            _states.Clear();
            _states.AddRange(nextStates);
            return true;
        }
        catch (Exception exception)
        {
            Error = "外部插件配置未保存：" + exception.Message;
            return false;
        }
        finally
        {
            IsSaving = false;
            _gate.Release();
            NotifyChanged();
        }
    }

    public async Task<bool> UninstallAsync(string pluginId)
    {
        await _gate.WaitAsync();
        IsSaving = true; Error = null;
        NotifyChanged();
        try
        {
            _store.Uninstall(pluginId);
            ReloadFromDiskInternal();
            ScriptReloadVersion++;
            var nextStates = _states.Where(item => !string.Equals(item.PluginId, pluginId, StringComparison.Ordinal)).ToList();
            await _save(nextStates.AsReadOnly());
            _states.Clear();
            _states.AddRange(nextStates);
            return true;
        }
        catch (Exception exception)
        {
            Error = "卸载外部插件失败：" + exception.Message;
            return false;
        }
        finally
        {
            IsSaving = false;
            _gate.Release();
            NotifyChanged();
        }
    }

    public async Task FlushAsync()
    {
        await _gate.WaitAsync();
        _gate.Release();
    }

    public static ExternalPluginInstanceState CreateDefaultState(InstalledExternalPlugin plugin, bool isVisible, bool approved)
    {
        var defaults = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in plugin.Manifest.Settings)
        {
            if (field.Type != ExternalPluginSettingType.Secret)
                defaults[field.Key] = field.Default ?? "";
        }
        return new ExternalPluginInstanceState
        {
            PluginId = plugin.Manifest.Id,
            IsVisible = isVisible,
            Title = plugin.Manifest.Name,
            Scale = 1,
            ApprovedPermissionFingerprint = approved ? plugin.PermissionFingerprint : null,
            Settings = defaults
        };
    }

    public static int ResolveRefreshIntervalSeconds(ExternalPluginManifest manifest, ExternalPluginInstanceState? state)
    {
        if (!string.IsNullOrWhiteSpace(manifest.RefreshIntervalSettingKey) &&
            state?.Settings is not null &&
            state.Settings.TryGetValue(manifest.RefreshIntervalSettingKey, out var raw) &&
            int.TryParse(raw, out var minutes) && minutes >= 1)
        {
            return Math.Clamp(minutes * 60, ExternalPluginManifest.MinimumRefreshSeconds, ExternalPluginManifest.MaximumRefreshSeconds);
        }
        return Math.Clamp(manifest.RefreshIntervalSeconds, ExternalPluginManifest.MinimumRefreshSeconds, ExternalPluginManifest.MaximumRefreshSeconds);
    }

    private void ReloadFromDiskInternal()
    {
        var result = _store.Discover();
        _installed.Clear();
        _installed.AddRange(result.Plugins);
        _warnings.Clear();
        _warnings.AddRange(result.Warnings);
    }

    private void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
