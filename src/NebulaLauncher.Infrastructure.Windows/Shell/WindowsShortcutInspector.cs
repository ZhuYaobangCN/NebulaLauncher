using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using NebulaLauncher.Application.Catalog;

namespace NebulaLauncher.Infrastructure.Windows.Shell;

public static class WindowsShortcutInspector
{
    // Called on the Shell STA worker. Loading metadata never resolves, repairs, or executes a link.
    public static ShortcutMetadata Read(string path)
    {
        try
        {
            var extension = Path.GetExtension(path);
            if (extension.Equals(".url", StringComparison.OrdinalIgnoreCase)) return ReadInternetShortcut(path);
            if (!extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)) return new(path);
            var link = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)link).Load(path, 0);
                var target = new StringBuilder(32768);
                var arguments = new StringBuilder(32768);
                var icon = new StringBuilder(32768);
                var workingDirectory = new StringBuilder(32768);
                link.GetPath(target, target.Capacity, 0, 4);
                link.GetArguments(arguments, arguments.Capacity);
                link.GetIconLocation(icon, icon.Capacity, out var index);
                link.GetWorkingDirectory(workingDirectory, workingDirectory.Capacity);
                var targetPath = Environment.ExpandEnvironmentVariables(target.ToString());
                return new(targetPath, arguments.ToString(), Environment.ExpandEnvironmentVariables(icon.ToString()),
                    index, !targetPath.StartsWith(@"\\", StringComparison.Ordinal) && Directory.Exists(targetPath),
                    Environment.ExpandEnvironmentVariables(workingDirectory.ToString()));
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }
        catch (Exception exception) when (exception is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new(); // Unknown/advertised links stay discoverable rather than being silently lost.
        }
    }

    // Called on an STA thread. Loading an optional template preserves its Shell flags (including Run as administrator).
    public static void CreateLink(string destination, ShortcutMetadata metadata, string? template = null)
    {
        if (string.IsNullOrWhiteSpace(metadata.TargetPath)) throw new ArgumentException("快捷方式目标为空。", nameof(metadata));
        var link = (IShellLinkW)new ShellLink();
        try
        {
            if (template is not null) ((IPersistFile)link).Load(template, 0);
            link.SetPath(metadata.TargetPath);
            link.SetArguments(metadata.Arguments);
            link.SetWorkingDirectory(metadata.WorkingDirectory);
            if (!string.IsNullOrEmpty(metadata.IconPath)) link.SetIconLocation(metadata.IconPath, metadata.IconIndex);
            ((IPersistFile)link).Save(destination, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    private static ShortcutMetadata ReadInternetShortcut(string path)
    {
        if (new FileInfo(path).Length > 65536) return new();
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var inSection = false;
        foreach (var line in File.ReadLines(path))
        {
            var text = line.Trim();
            if (text.StartsWith('[')) { inSection = text.Equals("[InternetShortcut]", StringComparison.OrdinalIgnoreCase); continue; }
            var separator = text.IndexOf('=');
            if (inSection && separator > 0) values[text[..separator].Trim()] = text[(separator + 1)..].Trim();
        }
        _ = int.TryParse(values.GetValueOrDefault("IconIndex"), out var iconIndex);
        var icon = Environment.ExpandEnvironmentVariables(values.GetValueOrDefault("IconFile") ?? "");
        if (!string.IsNullOrEmpty(icon) && !Path.IsPathRooted(icon)) icon = Path.GetFullPath(icon, Path.GetDirectoryName(path)!);
        return new(values.GetValueOrDefault("URL") ?? "", IconPath: icon, IconIndex: iconIndex);
    }

    public static void RewriteIcon(string source, string destination, string iconPath)
    {
        if (Path.GetExtension(source).Equals(".url", StringComparison.OrdinalIgnoreCase))
        {
            var metadata = Read(source);
            if (metadata.TargetPath.Any(c => c is '\r' or '\n') || iconPath.Any(c => c is '\r' or '\n')) throw new InvalidDataException("链接格式无效。");
            File.WriteAllText(destination, $"[InternetShortcut]\r\nURL={metadata.TargetPath}\r\nIconFile={iconPath}\r\nIconIndex=0\r\n", Encoding.Unicode); return;
        }
        var link = (IShellLinkW)new ShellLink();
        try { ((IPersistFile)link).Load(source, 0); link.SetIconLocation(iconPath, 0); ((IPersistFile)link).Save(destination, true); }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, nint findData, uint flags);
        void GetIDList(out nint idList);
        void SetIDList(nint idList);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder description, int count);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int count);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int count);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int count, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
