using System.Diagnostics;
using System.Runtime.InteropServices;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Shell;

public sealed class WindowsMediaFolderOpener : IMediaFolderOpener
{
    private readonly Func<string, bool> _directoryExists;
    private readonly Action<ProcessStartInfo> _startProcess;

    public WindowsMediaFolderOpener(Func<string, bool>? directoryExists = null,
        Action<ProcessStartInfo>? startProcess = null)
    {
        _directoryExists = directoryExists ?? Directory.Exists;
        _startProcess = startProcess ?? (info => { using var process = Process.Start(info); });
    }

    public string NormalizeDirectory(string path, bool requireExists = true)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("请选择媒体库文件夹。", nameof(path));
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim()).Replace('/', '\\');
        // Device namespaces and Shell/URI targets are not ordinary folders and must not reach ShellExecute.
        var isDrive = expanded.Length >= 3 && char.IsAsciiLetter(expanded[0]) && expanded[1] == ':' && expanded[2] == '\\';
        var isUnc = expanded.StartsWith(@"\\", StringComparison.Ordinal) &&
            !expanded.StartsWith(@"\\?\", StringComparison.Ordinal) && !expanded.StartsWith(@"\\.\", StringComparison.Ordinal);
        if ((!isDrive && !isUnc) || !Path.IsPathFullyQualified(expanded) || expanded.Any(char.IsControl) ||
            (isDrive ? expanded[2..] : expanded).Contains(':'))
            throw new ArgumentException("媒体库需使用完整的本地或网络共享文件夹路径。", nameof(path));
        var canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expanded));
        if (isUnc && canonical[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries).Length < 2)
            throw new ArgumentException("网络共享路径需包含服务器和共享文件夹。", nameof(path));
        if (requireExists && !_directoryExists(canonical))
            throw new DirectoryNotFoundException("媒体库文件夹不存在或暂时无法访问，请重新定位或稍后重试。");
        return canonical;
    }

    public void Open(string path)
    {
        // Recheck only on explicit activation: stale/offline entries remain in the settings list.
        var canonical = NormalizeDirectory(path);
        _startProcess(new ProcessStartInfo(canonical) { UseShellExecute = true, Verb = "open" });
    }

    public static IReadOnlyList<MediaFolderEntry> GetDefaultFolders()
    {
        var downloads = GetDownloadsDirectory();
        var candidates = new MediaFolderEntry[]
        {
            new("media:documents", "文档", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            new("media:downloads", "下载", downloads),
            new("media:pictures", "图片", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            new("media:videos", "视频", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
            new("media:music", "音乐", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic))
        };
        var opener = new WindowsMediaFolderOpener();
        var defaults = new List<MediaFolderEntry>();
        foreach (var candidate in candidates)
        {
            try
            {
                var path = opener.NormalizeDirectory(candidate.Path);
                if (!defaults.Any(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase)))
                    defaults.Add(candidate with { Path = path });
            }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
            { /* Redirected/unavailable known folders do not prevent the other defaults from appearing. */ }
        }
        return defaults;
    }

    private static string GetDownloadsDirectory()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        nint value = 0;
        try
        {
            // DONT_VERIFY retrieves redirected metadata without creating the known folder.
            return SHGetKnownFolderPath(ref id, 0x4000, 0, out value) == 0 && value != 0
                ? Marshal.PtrToStringUni(value) ?? "" : "";
        }
        finally { if (value != 0) Marshal.FreeCoTaskMem(value); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(ref Guid folderId, uint flags, nint token, out nint path);
}
