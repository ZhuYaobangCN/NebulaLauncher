namespace NebulaLauncher.Application.Catalog;

public static class VisibilityCustomizations
{
    public static string CategoryKey(string categoryId) => $"visibility:v1:category:{Uri.EscapeDataString(categoryId)}";
}
