using NebulaLauncher.Application.Catalog;

namespace NebulaLauncher.Tests;

public sealed class ShortcutPolicyTests
{
    [Theory]
    [InlineData("Uninstall Product", @"C:\Product\setup.exe", "")]
    [InlineData("Product", @"C:\Product\unins000.exe", "")]
    [InlineData("Product maintenance", @"C:\Product\uninstall64.exe", "")]
    [InlineData("卸载某软件", @"C:\Product\tool.exe", "")]
    [InlineData("Product maintenance", @"C:\Product\setup.exe", "--uninstall")]
    [InlineData("Product maintenance", @"C:\Windows\System32\msiexec.exe", "/x{A0000000-0000-0000-0000-000000000000}")]
    [InlineData("Product manual", @"C:\Product\tool.exe", "")]
    [InlineData("说明书", @"C:\Product\guide.pdf", "")]
    [InlineData("浏览说明", @"C:\Product\index.html", "")]
    [InlineData("Readme", "", "")]
    [InlineData("产品官网", "https://example.com", "")]
    [InlineData("说明", @"C:\Windows\hh.exe", @"C:\Product\guide.chm")]
    [InlineData("说明", @"C:\Windows\notepad.exe", "\"C:\\Product\\notes.txt\"")]
    public void ExcludesClearAuxiliaryEntries(string name, string target, string arguments) =>
        Assert.NotNull(ShortcutInclusionPolicy.ExclusionReason(name, new(target, arguments)));

    [Theory]
    [InlineData("HelpDesk", @"C:\Tools\HelpDesk.exe", "")]
    [InlineData("ManualTool", @"C:\Tools\ManualTool.exe", "")]
    [InlineData("Terminal", @"C:\Tools\terminal.exe", "--profile development")]
    [InlineData("Game", "steam://rungameid/12345", "")]
    [InlineData("Game", "com.epicgames.launcher://apps/example?action=launch", "")]
    [InlineData("邮件", @"C:\Browser\msedge.exe", "--app=https://example.com")]
    [InlineData("未知快捷方式", "", "")]
    [InlineData("notepad", @"C:\Windows\notepad.exe", "")]
    public void KeepsApplicationsProtocolsAndAmbiguousLinks(string name, string target, string arguments) =>
        Assert.Null(ShortcutInclusionPolicy.ExclusionReason(name, new(target, arguments)));

    [Fact]
    public void ExcludesFolderLinks() =>
        Assert.NotNull(ShortcutInclusionPolicy.ExclusionReason("工作目录", new(@"C:\Work", IsDirectory: true)));
}
