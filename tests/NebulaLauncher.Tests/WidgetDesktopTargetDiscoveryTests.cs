using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class WidgetDesktopTargetDiscoveryTests
{
    [Fact]
    public void WorkingProgmanPathIsPreferredWithoutEnumeratingOtherWindows()
    {
        var native = new Native();

        var targets = new WidgetDesktopTargetDiscovery(native).GetTargets();

        Assert.Equal(new WidgetDesktopTargets(1, 2, 3), targets); Assert.Equal(0, native.Enumerations);
    }

    [Fact]
    public void SameShellWorkersExistingIconHostIsAcceptedWhenProgmanHasNoIcons()
    {
        var native = new Native(); native.Children.Remove((1, "SHELLDLL_DefView"));
        native.Hidden.Add(1); // Progman itself need not remain visible after Explorer moves its icon view.

        var targets = new WidgetDesktopTargetDiscovery(native).GetTargets();

        Assert.Equal(new WidgetDesktopTargets(4, 5, 6), targets); Assert.Equal(1, native.Enumerations);
    }

    [Theory]
    [InlineData("foreign-worker")]
    [InlineData("foreign-icons")]
    [InlineData("foreign-list")]
    [InlineData("wrong-worker-class")]
    [InlineData("wrong-icons-class")]
    [InlineData("wrong-list-class")]
    [InlineData("wrong-icons-parent")]
    [InlineData("wrong-list-parent")]
    [InlineData("hidden-worker")]
    [InlineData("hidden-icons")]
    [InlineData("hidden-list")]
    [InlineData("disabled-list")]
    public void ForeignMalformedHiddenOrDisabledHostsAreRejected(string invalid)
    {
        var native = new Native(); native.Children.Remove((1, "SHELLDLL_DefView"));
        switch (invalid)
        {
            case "foreign-worker": native.Processes[4] = 20; break;
            case "foreign-icons": native.Processes[5] = 20; break;
            case "foreign-list": native.Processes[6] = 20; break;
            case "wrong-worker-class": native.Classes[4] = "OtherWindow"; break;
            case "wrong-icons-class": native.Classes[5] = "OtherWindow"; break;
            case "wrong-list-class": native.Classes[6] = "OtherWindow"; break;
            case "wrong-icons-parent": native.Parents[5] = 1; break;
            case "wrong-list-parent": native.Parents[6] = 4; break;
            case "hidden-worker": native.Hidden.Add(4); break;
            case "hidden-icons": native.Hidden.Add(5); break;
            case "hidden-list": native.Hidden.Add(6); break;
            case "disabled-list": native.Disabled.Add(6); break;
        }

        Assert.Throws<InvalidOperationException>(() => new WidgetDesktopTargetDiscovery(native).GetTargets());
    }

    [Fact]
    public void ShellChangeDuringDiscoveryDoesNotReturnAStaleHost()
    {
        var native = new Native { ChangeShellAfterFirstRead = true };
        Assert.Throws<InvalidOperationException>(() => new WidgetDesktopTargetDiscovery(native).GetTargets());
    }

    private sealed class Native : IWidgetDesktopTargetNative
    {
        public readonly Dictionary<nint, uint> Processes = new() { [1] = 10, [2] = 10, [3] = 10, [4] = 10, [5] = 10, [6] = 10 };
        public readonly Dictionary<nint, string> Classes = new() { [1] = "Progman", [2] = "SHELLDLL_DefView", [3] = "SysListView32", [4] = "WorkerW", [5] = "SHELLDLL_DefView", [6] = "SysListView32" };
        public readonly Dictionary<nint, nint> Parents = new() { [2] = 1, [3] = 2, [5] = 4, [6] = 5 };
        public readonly Dictionary<(nint Parent, string Class), nint> Children = new()
        { [(1, "SHELLDLL_DefView")] = 2, [(2, "SysListView32")] = 3, [(4, "SHELLDLL_DefView")] = 5, [(5, "SysListView32")] = 6 };
        public readonly HashSet<nint> Hidden = [], Disabled = [];
        public int Enumerations;
        public bool ChangeShellAfterFirstRead;
        private int _shellReads;
        public nint ShellWindow() => ChangeShellAfterFirstRead && _shellReads++ > 0 ? 999 : 1;
        public uint Process(nint window) => Processes.GetValueOrDefault(window);
        public string ClassName(nint window) => Classes.GetValueOrDefault(window, "");
        public bool Visible(nint window) => !Hidden.Contains(window);
        public bool Enabled(nint window) => !Disabled.Contains(window);
        public nint Parent(nint window) => Parents.GetValueOrDefault(window);
        public nint FindChild(nint parent, string className) => Children.GetValueOrDefault((parent, className));
        public IReadOnlyList<nint> TopLevelWindows() { Enumerations++; return [1, 4]; }
    }
}
