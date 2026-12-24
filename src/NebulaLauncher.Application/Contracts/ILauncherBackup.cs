using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Contracts;

public sealed record LauncherBackupSnapshot(CatalogSnapshot Catalog, IReadOnlyList<UserCustomization> Customizations);
public sealed record BackupLink(string ItemId, string LinkEntry, string? IconEntry);
public sealed record BackupCustomIcon(string ItemId, string IconEntry);
public sealed record BackupManifest(int Version, CatalogSnapshot Catalog, IReadOnlyList<UserCustomization> Customizations,
    IReadOnlyList<BackupLink> Links, IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<BackupCustomIcon>? CustomIcons { get; init; }
}
public sealed record BackupPreview(string ArchivePath, string Digest, BackupManifest Manifest);
public sealed record BackupImportResult(LauncherBackupSnapshot Snapshot, int Added, int Kept, IReadOnlyList<string> Warnings);

public interface ILauncherBackup
{
    Task<IReadOnlyList<string>> ExportAsync(string path, LauncherBackupSnapshot snapshot, CancellationToken cancellationToken);
    Task<BackupPreview> InspectAsync(string path, CancellationToken cancellationToken);
    Task<BackupImportResult> ImportAsync(BackupPreview preview, LauncherBackupSnapshot current, CancellationToken cancellationToken);
}
