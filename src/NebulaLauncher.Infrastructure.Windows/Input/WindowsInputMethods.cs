using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Input;

public sealed class WindowsInputMethods : IInputMethodController
{
    private sealed record NativeProfile(InputMethodProfile Choice, TsfProfile Native);
    private readonly Dictionary<string, NativeProfile> _profiles = new(StringComparer.Ordinal);
    private static readonly Guid KeyboardCategory = new("34745c63-b2f0-4784-8b67-5e12c8701a31");

    public IReadOnlyList<InputMethodProfile> GetProfiles()
    {
        _profiles.Clear();
        object? instance = null; IEnumProfiles? enumerator = null;
        try
        {
            instance = CreateManager();
            var manager = (IProfileManager)instance;
            Marshal.ThrowExceptionForHR(manager.EnumProfiles(0, out enumerator));
            while (enumerator.Next(1, out var profile, out var fetched) >= 0 && fetched == 1)
            {
                if ((profile.Flags & 2) == 0 || profile.Type == 1 && profile.Category != KeyboardCategory) continue;
                Add(profile);
            }
        }
        catch (COMException) { /* Installed HKLs remain available if TSF enumeration fails. */ }
        finally { Release(enumerator); Release(instance); }
        var count = GetKeyboardLayoutList(0, null);
        var layouts = new nint[Math.Max(count, 0)];
        count = GetKeyboardLayoutList(layouts.Length, layouts);
        foreach (var layout in layouts.Take(count))
            Add(new() { Type = 2, Language = unchecked((ushort)layout.ToInt64()), Layout = layout, Flags = 2 });
        return _profiles.Values.Select(p => p.Choice).OrderBy(p => p.Name, StringComparer.CurrentCulture).ToArray();
    }

    private void Add(TsfProfile profile)
    {
        var id = profile.Type == 2 ? $"hkl:{unchecked((uint)profile.Layout.ToInt64()):X8}" :
            $"tip:{profile.Language:X4}:{profile.ClassId:D}:{profile.Profile:D}";
        string culture;
        try { culture = CultureInfo.GetCultureInfo(profile.Language).DisplayName; }
        catch (CultureNotFoundException) { culture = $"语言 {profile.Language:X4}"; }
        var name = culture;
        if (profile.Type == 1)
        {
            var keyPath = $@"SOFTWARE\Microsoft\CTF\TIP\{{{profile.ClassId:D}}}\LanguageProfile\0x{profile.Language:X8}\{{{profile.Profile:D}}}";
            using var key = Registry.LocalMachine.OpenSubKey(keyPath);
            var description = key?.GetValue("Description") as string;
            if (!string.IsNullOrWhiteSpace(description)) name += " · " + ResolveDescription(description);
            else name += " · 输入法 " + profile.Profile.ToString("D")[..8];
        }
        else
        {
            var klid = unchecked((uint)profile.Layout.ToInt64()).ToString("X8");
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts\{klid}");
            var text = key?.GetValue("Layout Text") as string;
            name += " · " + (text ?? "键盘布局");
        }
        _profiles[id] = new(new(id, name), profile);
    }

    private static string ResolveDescription(string value)
    {
        if (!value.StartsWith('@')) return value;
        var buffer = new System.Text.StringBuilder(512);
        return SHLoadIndirectString(value, buffer, buffer.Capacity, 0) == 0 ? buffer.ToString() : "输入法";
    }

    public IDisposable? BeginLauncherEnglish()
    {
        var before = GetKeyboardLayout(0);
        var count = GetKeyboardLayoutList(0, null); var layouts = new nint[Math.Max(count, 0)];
        count = GetKeyboardLayoutList(layouts.Length, layouts);
        var english = layouts.Take(count).FirstOrDefault(h => (unchecked((ushort)h.ToInt64()) & 0x3ff) == 9);
        if (english == 0 || english == before || ActivateKeyboardLayout(english, 0) == 0) return null;
        return new EnglishScope(before, english);
    }

    private sealed class EnglishScope(nint before, nint applied) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return; _disposed = true;
            // An explicit user change during the temporary scope takes precedence.
            if (GetKeyboardLayout(0) == applied) ActivateKeyboardLayout(before, 0);
        }
    }

    public bool Apply(ForegroundApplication foreground, string profileId, out string? error)
    {
        error = null;
        if (!_profiles.TryGetValue(profileId, out var found))
        { GetProfiles(); if (!_profiles.TryGetValue(profileId, out found)) { error = "已配置的输入法未安装或已停用，请重新选择。"; return false; } }
        var window = new nint(foreground.WindowToken);
        if (window == 0 || GetForegroundWindow() != window) { error = "前台应用已经改变，本次未切换输入法。"; return false; }
        var profile = found.Native;
        var layout = profile.Type == 2 ? profile.Layout : profile.Substitute;
        if (layout == 0)
        {
            var layouts = new nint[GetKeyboardLayoutList(0, null)]; var count = GetKeyboardLayoutList(layouts.Length, layouts);
            layout = layouts.Take(count).FirstOrDefault(h => unchecked((ushort)h.ToInt64()) == profile.Language);
        }
        // No defaults, registry enable flags or synthetic keystrokes are changed.
        object? manager = null;
        try
        {
            manager = CreateManager();
            if (GetForegroundWindow() != window) return false;
            var hr = ((IProfileManager)manager).ActivateProfile(profile.Type, profile.Language,
                ref profile.ClassId, ref profile.Profile, profile.Type == 2 ? profile.Layout : 0, 0x20000004);
            if (hr != 0) { error = "Windows 未接受该输入法，请检查它是否已启用。"; return false; }
            if (layout != 0 && GetForegroundWindow() == window && !PostMessage(window, 0x0050, 0, layout))
            { error = "无法请求此应用切换输入法，可能是窗口权限不同。"; return false; }
            return true;
        }
        catch (COMException) { error = "Windows 输入法服务暂不可用。"; return false; }
        finally { Release(manager); }
    }

    private static object CreateManager() => Activator.CreateInstance(Type.GetTypeFromCLSID(new("33C53A50-F456-4884-B049-85FD643ECFED"), true)!)!;
    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }

    [StructLayout(LayoutKind.Sequential)]
    private struct TsfProfile
    {
        public uint Type; public ushort Language; public Guid ClassId, Profile, Category;
        public nint Substitute; public uint Capabilities; public nint Layout; public uint Flags;
    }
    [ComImport, Guid("71c6e74c-0f28-11d8-a82a-00065b84435c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProfileManager
    {
        [PreserveSig] int ActivateProfile(uint type, ushort language, ref Guid clsid, ref Guid profile, nint layout, uint flags);
        [PreserveSig] int DeactivateProfile(uint type, ushort language, ref Guid clsid, ref Guid profile, nint layout, uint flags);
        [PreserveSig] int GetProfile(uint type, ushort language, ref Guid clsid, ref Guid profile, nint layout, out TsfProfile result);
        [PreserveSig] int EnumProfiles(ushort language, out IEnumProfiles enumerator);
    }
    [ComImport, Guid("71c6e74d-0f28-11d8-a82a-00065b84435c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumProfiles
    {
        [PreserveSig] int Clone(out IEnumProfiles enumerator);
        [PreserveSig] int Next(uint count, out TsfProfile profile, out uint fetched);
        [PreserveSig] int Reset();
        [PreserveSig] int Skip(uint count);
    }
    [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int count, [Out] nint[]? layouts);
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] private static extern nint ActivateKeyboardLayout(nint layout, uint flags);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessage(nint hwnd, uint message, nint wparam, nint lparam);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int SHLoadIndirectString(string source, System.Text.StringBuilder output, int count, nint reserved);
}
