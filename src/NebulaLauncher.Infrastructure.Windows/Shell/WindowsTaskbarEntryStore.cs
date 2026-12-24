using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using NebulaLauncher.Application.Catalog;

namespace NebulaLauncher.Infrastructure.Windows.Shell;

public static class WindowsTaskbarIdentity
{
    public static string CreateApplicationId(string dataRoot)
    {
        if (!Path.IsPathFullyQualified(dataRoot) || dataRoot.Any(c => c == '"' || char.IsControl(c)))
            throw new ArgumentException("数据目录必须是有效的绝对路径。", nameof(dataRoot));
        var canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot)).ToUpperInvariant();
        return "EterMory.NebulaLauncher." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..32];
    }

    public static void ApplyProcessIdentity(string executablePath, string dataRoot)
    {
        ValidateExecutable(executablePath);
        Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID(CreateApplicationId(dataRoot)));
    }

    internal static string ValidateExecutable(string executablePath)
    {
        if (!Path.IsPathFullyQualified(executablePath) || executablePath.Any(c => c == '"' || char.IsControl(c)) ||
            !Path.GetFileName(executablePath).Equals("NebulaLauncher.App.exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请使用构建生成的 NebulaLauncher.App.exe 创建任务栏入口。", nameof(executablePath));
        return Path.GetFullPath(executablePath);
    }

    internal static string Quote(string value)
    {
        if (value.Any(c => c == '"' || char.IsControl(c))) throw new ArgumentException("路径包含无效字符。");
        var trailing = value.Length - value.TrimEnd('\\').Length;
        return "\"" + value + new string('\\', trailing) + "\"";
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string applicationId);
}

public sealed class WindowsTaskbarEntryStore : ITaskbarEntryStore
{
    private readonly string _executablePath;
    private readonly string _dataRoot;
    private readonly ShellStaWorker _worker;
    public string ApplicationId { get; }
    public string ShortcutPath { get; }
    public string Arguments { get; }

    /// <param name="entryDirectory">Used by isolated metadata tests; normal settings use the current-user Start menu.</param>
    public WindowsTaskbarEntryStore(string executablePath, string dataRoot, ShellStaWorker worker, string? entryDirectory = null)
    {
        _executablePath = WindowsTaskbarIdentity.ValidateExecutable(executablePath);
        ApplicationId = WindowsTaskbarIdentity.CreateApplicationId(dataRoot);
        _dataRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
        _worker = worker;
        Arguments = "--data-dir " + WindowsTaskbarIdentity.Quote(_dataRoot);
        var directory = entryDirectory is not null ? Path.GetFullPath(entryDirectory) :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Nebula Launcher");
        ShortcutPath = Path.Combine(directory, "Nebula Launcher - 星云启动器 " + ApplicationId[^12..] + ".lnk");
    }

    public Task<string> EnsureEntryAsync(CancellationToken cancellationToken) =>
        _worker.RunAsync(() => EnsureEntry(cancellationToken), cancellationToken);

    private string EnsureEntry(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(_executablePath)) throw new FileNotFoundException("启动器程序不存在。", _executablePath);
        byte[]? existing = null;
        if (File.Exists(ShortcutPath))
        {
            existing = ReadBounded(ShortcutPath);
            var metadata = WindowsShortcutInspector.Read(ShortcutPath);
            if (!string.Equals(ReadApplicationId(ShortcutPath), ApplicationId, StringComparison.Ordinal) ||
                !Path.GetFileName(metadata.TargetPath).Equals("NebulaLauncher.App.exe", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(metadata.Arguments, Arguments, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("同名入口不属于当前启动器数据目录；现有文件已保留。");
            if (string.Equals(metadata.TargetPath, _executablePath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(metadata.IconPath, _executablePath, StringComparison.OrdinalIgnoreCase) && metadata.IconIndex == 0 &&
                string.Equals(metadata.WorkingDirectory, Path.GetDirectoryName(_executablePath), StringComparison.OrdinalIgnoreCase))
                return ShortcutPath;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(ShortcutPath)!);
        var temporary = Path.Combine(Path.GetDirectoryName(ShortcutPath)!, ".nebula-" + Guid.NewGuid().ToString("N") + ".lnk");
        try
        {
            WindowsShortcutInspector.CreateLink(temporary, new ShortcutMetadata(_executablePath, Arguments,
                _executablePath, 0, WorkingDirectory: Path.GetDirectoryName(_executablePath)!));
            WriteApplicationId(temporary, ApplicationId);
            cancellationToken.ThrowIfCancellationRequested();
            if (existing is null)
            {
                // No overwrite when another file appeared during preparation.
                File.Move(temporary, ShortcutPath);
            }
            else
            {
                if (!File.Exists(ShortcutPath) || !ReadBounded(ShortcutPath).AsSpan().SequenceEqual(existing))
                    throw new InvalidOperationException("入口在准备期间被修改；现有文件已保留。");
                File.Move(temporary, ShortcutPath, true);
            }
            return ShortcutPath;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static byte[] ReadBounded(string path)
    {
        if (new FileInfo(path).Length > 1_048_576) throw new InvalidDataException("任务栏入口异常，现有文件已保留。");
        return File.ReadAllBytes(path);
    }

    public static string? ReadApplicationId(string shortcutPath)
    {
        var link = new ShellLink();
        var variant = new PropertyVariant();
        try
        {
            ((IPersistFile)link).Load(shortcutPath, 0);
            var key = AppUserModelId;
            Marshal.ThrowExceptionForHR(((IPropertyStore)link).GetValue(in key, out variant));
            return variant.Type == 31 ? Marshal.PtrToStringUni(variant.Pointer) : null;
        }
        finally { _ = PropVariantClear(ref variant); Marshal.FinalReleaseComObject(link); }
    }

    private static void WriteApplicationId(string shortcutPath, string applicationId)
    {
        var link = new ShellLink();
        var variant = new PropertyVariant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(applicationId) };
        try
        {
            ((IPersistFile)link).Load(shortcutPath, 2);
            var store = (IPropertyStore)link;
            var key = AppUserModelId;
            Marshal.ThrowExceptionForHR(store.SetValue(in key, in variant));
            Marshal.ThrowExceptionForHR(store.Commit());
            ((IPersistFile)link).Save(shortcutPath, true);
        }
        finally { _ = PropVariantClear(ref variant); Marshal.FinalReleaseComObject(link); }
    }

    private static readonly PropertyKey AppUserModelId = new(new("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3"), 5);
    [StructLayout(LayoutKind.Sequential)] private readonly struct PropertyKey(Guid formatId, uint propertyId)
    { public readonly Guid FormatId = formatId; public readonly uint PropertyId = propertyId; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropertyVariant
    { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public nint Pointer; }
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink { }
    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out PropertyVariant value);
        [PreserveSig] int SetValue(in PropertyKey key, in PropertyVariant value);
        [PreserveSig] int Commit();
    }
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropertyVariant variant);
}

public static class WindowsTaskbarEntrySelector
{
    /// <summary>Called only after the user explicitly chooses the manual path.</summary>
    public static void Select(string path, Action<ProcessStartInfo>? start = null)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
            path.Any(c => c == '"' || char.IsControl(c))) throw new ArgumentException("任务栏入口路径无效。", nameof(path));
        var canonical = Path.GetFullPath(path);
        if (!File.Exists(canonical)) throw new FileNotFoundException("任务栏入口不存在。", canonical);
        var process = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        { UseShellExecute = true, Arguments = "/select," + WindowsTaskbarIdentity.Quote(canonical) };
        if (start is not null) start(process); else { using var started = Process.Start(process); }
    }
}
