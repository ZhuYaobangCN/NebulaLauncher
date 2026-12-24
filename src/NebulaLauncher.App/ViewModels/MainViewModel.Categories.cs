using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Interaction;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    public async Task<bool> UpdateCategoryAsync(string categoryId, string? name, string? accent)
    {
        if (!IsSettingsOpen || IsSavingLayout || Session.Stage == LauncherStage.Hidden) return false;
        _isSavingLayout = true; NotifySavingLayout();
        try
        {
            var category = CategoryAppearance.Update(_sourceCatalog, categoryId, name, accent);
            if (_sourceCatalog.Categories.First(c => c.Id == categoryId) == category)
            { Status = "分类名称和颜色没有变化。"; return true; }
            var updated = _sourceCatalog with
            { Categories = _sourceCatalog.Categories.Select(c => c.Id == categoryId ? category : c).ToArray() };
            if (SaveCatalogAsync is not null) await SaveCatalogAsync(updated);
            else if (!IsDemo) throw new InvalidOperationException("分类存储尚未就绪。");
            _sourceCatalog = updated;
            RefreshProjection(); Rebuild();
            Status = $"已更新“{category.Name}”的名称和颜色。" + (IsDemo ? "演示模式只在本次运行保留。" : "");
            return true;
        }
        catch (Exception exception) { Status = $"分类未保存，已保留原名称和颜色：{exception.Message}"; return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); }
    }
}
