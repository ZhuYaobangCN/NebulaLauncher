// Keep this file compatible with C# 5: the exact source is embedded for Windows PowerShell 5.1 Add-Type.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace NebulaLauncher.Infrastructure.Windows.Maintenance
{
    public static class MaintenanceTemporaryCleanupNative
    {
        private const int MaximumEntries = 10000;

        public static bool TryClean(string temporary, string nonce, string allowedTemporaryRoot, out string reason)
        {
            reason = String.Empty;
            try
            {
                if (!Regex.IsMatch(nonce, "\\A[0-9a-f]{32}\\z", RegexOptions.CultureInvariant))
                    throw new InvalidDataException("The helper workspace nonce is invalid.");
                string allowed = Path.GetFullPath(allowedTemporaryRoot).TrimEnd(Path.DirectorySeparatorChar);
                string expected = Path.Combine(allowed, "NebulaLauncher-Uninstall-" + nonce);
                string root = Path.GetFullPath(temporary).TrimEnd(Path.DirectorySeparatorChar);
                if (!IsAbsoluteLocal(temporary) || root.StartsWith("\\\\", StringComparison.Ordinal) ||
                    !root.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The helper workspace is outside its allowed temporary directory.");
                if (!Directory.Exists(root)) return true;
                using (DirectoryLease lease = new DirectoryLease(root))
                {
                    List<FileCandidate> files = new List<FileCandidate>();
                    List<string> directories = new List<string>();
                    int count = 0;
                    Preview(root, lease, files, directories, 0, ref count);
                    // Nothing is deleted until the entire initial tree is confirmed free of links.
                    foreach (FileCandidate candidate in files) DeleteFile(candidate);
                    for (int i = directories.Count - 1; i >= 0; i--) lease.DeleteEmptyDirectory(directories[i]);
                    lease.DeleteEmptyDirectory(root);
                }
                return true;
            }
            catch (Exception exception)
            {
                reason = "Temporary helper files were retained: " + exception.Message;
                return false;
            }
        }

        private static void Preview(string directory, DirectoryLease lease, List<FileCandidate> files, List<string> directories, int depth, ref int count)
        {
            if (depth > 32) throw new InvalidDataException("The helper workspace has too many directory levels.");
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                if (++count > MaximumEntries) throw new InvalidDataException("The helper workspace contains too many entries.");
                FileInformation info;
                using (SafeFileHandle handle = Open(path, 0, 3))
                {
                    info = Information(handle);
                    if ((info.Attributes & 0x400) != 0) throw new InvalidDataException("The helper workspace contains a directory or file link.");
                }
                if ((info.Attributes & 0x10) != 0)
                {
                    lease.HoldChild(path);
                    directories.Add(path);
                    Preview(path, lease, files, directories, depth + 1, ref count);
                }
                else files.Add(new FileCandidate(path, Size(info), WriteStamp(info)));
            }
        }

        private static void DeleteFile(FileCandidate candidate)
        {
            using (SafeFileHandle handle = Open(candidate.Path, 0x00010080, 3))
            {
                FileInformation info = Information(handle);
                if ((info.Attributes & (0x400 | 0x10)) != 0 || Size(info) != candidate.Size || WriteStamp(info) != candidate.WriteStamp)
                    throw new InvalidDataException("A helper workspace file changed after preview.");
                DeleteHandle(handle);
            }
        }

        private static long Size(FileInformation info) { return ((long)info.FileSizeHigh << 32) | info.FileSizeLow; }
        private static bool IsAbsoluteLocal(string path)
        { return path.Length > 2 && Char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/'); }
        private static long WriteStamp(FileInformation info)
        { return ((long)(uint)info.LastWriteTime.dwHighDateTime << 32) | (uint)info.LastWriteTime.dwLowDateTime; }

        private sealed class FileCandidate
        {
            public readonly string Path; public readonly long Size; public readonly long WriteStamp;
            public FileCandidate(string path, long size, long writeStamp) { Path = path; Size = size; WriteStamp = writeStamp; }
        }

        private sealed class DirectoryLease : IDisposable
        {
            private readonly Dictionary<string, SafeFileHandle> _handles = new Dictionary<string, SafeFileHandle>(StringComparer.OrdinalIgnoreCase);
            private readonly List<string> _order = new List<string>();
            private readonly string _root;
            public DirectoryLease(string root)
            {
                _root = root;
                try
                {
                    string drive = Path.GetPathRoot(root) ?? String.Empty;
                    if (drive.Length == 0 || drive.StartsWith("\\\\", StringComparison.Ordinal)) throw new InvalidDataException("The helper workspace drive is invalid.");
                    string current = drive;
                    Hold(current, false);
                    string[] parts = root.Substring(drive.Length).Split(new char[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < parts.Length; i++)
                    { current = Path.Combine(current, parts[i]); Hold(current, i == parts.Length - 1); }
                }
                catch { Dispose(); throw; }
            }
            public void HoldChild(string path)
            {
                if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("A helper child path is outside its workspace.");
                Hold(path, true);
            }
            private void Hold(string path, bool deletable)
            {
                if (_handles.ContainsKey(path)) return;
                SafeFileHandle handle = Open(path, deletable ? 0x00010080u : 0u, 1);
                try
                {
                    FileInformation info = Information(handle);
                    if ((info.Attributes & 0x400) != 0 || (info.Attributes & 0x10) == 0)
                        throw new InvalidDataException("A helper directory is a link or is no longer a directory.");
                    _handles.Add(path, handle); _order.Add(path);
                }
                catch { handle.Dispose(); throw; }
            }
            public void DeleteEmptyDirectory(string path)
            {
                SafeFileHandle handle = _handles[path];
                // FILE_DISPOSITION_INFO fails for nonempty directories; it never recursively deletes a tree.
                DeleteHandle(handle); _handles.Remove(path); handle.Dispose();
            }
            public void Dispose()
            {
                for (int i = _order.Count - 1; i >= 0; i--)
                    if (_handles.ContainsKey(_order[i])) _handles[_order[i]].Dispose();
                _handles.Clear(); _order.Clear();
            }
        }

        private static SafeFileHandle Open(string path, uint access, uint sharing)
        {
            SafeFileHandle handle = CreateFile(path, access, sharing, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            if (!handle.IsInvalid) return handle;
            int error = Marshal.GetLastWin32Error(); handle.Dispose();
            throw new Win32Exception(error, "The helper path cannot be opened without following links.");
        }
        private static FileInformation Information(SafeFileHandle handle)
        {
            FileInformation info;
            if (!GetFileInformationByHandle(handle, out info)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return info;
        }
        private static void DeleteHandle(SafeFileHandle handle)
        {
            FileDisposition disposition = new FileDisposition(); disposition.Delete = true;
            if (!SetFileInformationByHandle(handle, 4, ref disposition, Marshal.SizeOf(typeof(FileDisposition))))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The helper path could not be removed safely.");
        }
        [StructLayout(LayoutKind.Sequential)] private struct FileInformation
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
            public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
        }
        [StructLayout(LayoutKind.Sequential)] private struct FileDisposition { [MarshalAs(UnmanagedType.Bool)] public bool Delete; }
        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint sharing, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref FileDisposition info, int size);
    }
}
