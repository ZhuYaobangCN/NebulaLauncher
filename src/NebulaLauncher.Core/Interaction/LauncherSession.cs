using NebulaLauncher.Core.Search;

namespace NebulaLauncher.Core.Interaction;

public enum LauncherStage { Hidden, Overview, Category, Search }

public sealed class LauncherSession
{
    public LauncherStage Stage { get; private set; } = LauncherStage.Hidden;
    public string? ActiveCategoryId { get; private set; }
    public char? SearchInitial { get; private set; }

    public void Open()
    {
        Stage = LauncherStage.Overview;
        ActiveCategoryId = null;
        SearchInitial = null;
    }

    public bool Expand(string categoryId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(categoryId);
        if (Stage != LauncherStage.Overview) return false;
        ActiveCategoryId = categoryId;
        Stage = LauncherStage.Category;
        return true;
    }

    // Pointer exit deliberately does not change the session: gaps remain traversable.
    public void Back() => Open();

    public bool Search(char initial)
    {
        if (Stage is not (LauncherStage.Overview or LauncherStage.Search) || !InitialMatcher.IsSupportedInitial(initial)) return false;
        initial = char.ToUpperInvariant(initial);
        Stage = LauncherStage.Search;
        ActiveCategoryId = null;
        SearchInitial = initial;
        return true;
    }

    public void Hide()
    {
        Stage = LauncherStage.Hidden;
        ActiveCategoryId = null;
        SearchInitial = null;
    }
}
