using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Search;

namespace NebulaLauncher.Tests;

public sealed class SymbolSearchTests
{
    [Theory]
    [InlineData("7-Zip")]
    [InlineData("0工具")]
    [InlineData("１２工具")]
    [InlineData("①工具")]
    [InlineData("Ⅳ工具")]
    [InlineData("²工具")]
    [InlineData("½工具")]
    [InlineData("٣ أدوات")]
    [InlineData("(Tool)")]
    [InlineData("【办公】")]
    [InlineData("_Tools")]
    [InlineData(";Tools")]
    [InlineData("；工具")]
    [InlineData("+Tools")]
    [InlineData("$Tools")]
    [InlineData("￥工具")]
    [InlineData("™工具")]
    [InlineData("©工具")]
    [InlineData("🛠工具")]
    [InlineData("🎮游戏")]
    [InlineData("  7-Zip")]
    [InlineData("\t\r\n　①工具")]
    [InlineData("\u00A0【办公】")]
    public void SymbolGroupMatchesOriginalLeadingUnicodeNumberPunctuationOrSymbol(string name) =>
        Assert.True(InitialMatcher.Matches(name, InitialMatcher.SymbolInitial));

    [Theory]
    [InlineData("")]
    [InlineData(" \t\r\n　")]
    [InlineData("Visual Studio")]
    [InlineData("  微信")]
    [InlineData("办公")]
    [InlineData("ＶＳ Code")]
    [InlineData("V+Tools")]
    [InlineData("Tools 7")]
    [InlineData("工具①")]
    [InlineData("App 🎮")]
    [InlineData("éTools")]
    [InlineData("\u0301Tools")]
    public void SymbolGroupDoesNotSearchInsideNamesOrSkipLeadingLettersAndMarks(string name) =>
        Assert.False(InitialMatcher.Matches(name, InitialMatcher.SymbolInitial));

    [Theory]
    [InlineData("Visual Studio", 'v', true)]
    [InlineData("ＶＳ Code", 'V', true)]
    [InlineData("【办公】", 'B', true)]
    [InlineData("🎮游戏", 'Y', true)]
    [InlineData("$Word", 'W', true)]
    [InlineData("微信", 'w', true)]
    [InlineData("重装工具", 'C', true)]
    [InlineData("重装工具", 'Z', true)]
    [InlineData("重庆", 'Q', false)]
    [InlineData("7-Zip", 'Z', false)]
    public void AddingSymbolGroupPreservesLetterAndPinyinRules(string name, char initial, bool expected) =>
        Assert.Equal(expected, InitialMatcher.Matches(name, initial));

    [Fact]
    public void DecorationCanAppearInBothLetterAndSymbolGroups()
    {
        Assert.True(InitialMatcher.Matches("【办公】", InitialMatcher.SymbolInitial));
        Assert.True(InitialMatcher.Matches("【办公】", 'B'));
        // Compatibility normalization makes IV searchable under I, while its original category is a number.
        Assert.True(InitialMatcher.Matches("Ⅳ工具", InitialMatcher.SymbolInitial));
        Assert.True(InitialMatcher.Matches("Ⅳ工具", 'I'));
    }

    [Theory]
    [InlineData('A', true)]
    [InlineData('Z', true)]
    [InlineData('a', true)]
    [InlineData('z', true)]
    [InlineData(';', true)]
    [InlineData(':', false)]
    [InlineData('1', false)]
    [InlineData('0', false)]
    [InlineData('；', false)]
    [InlineData(' ', false)]
    [InlineData('\0', false)]
    [InlineData('中', false)]
    [InlineData('ſ', false)]
    public void SupportedInitialsAreOnlyAsciiLettersAndSymbolGroup(char initial, bool expected) =>
        Assert.Equal(expected, InitialMatcher.IsSupportedInitial(initial));

    [Fact]
    public void SessionSwitchesBetweenSymbolAndLetterSearchAndClearsOnReturnOrHide()
    {
        var session = new LauncherSession();
        Assert.False(session.Search(InitialMatcher.SymbolInitial));
        Assert.Equal(LauncherStage.Hidden, session.Stage); Assert.Null(session.SearchInitial);
        session.Open(); Assert.True(session.Search(InitialMatcher.SymbolInitial));
        Assert.Equal(LauncherStage.Search, session.Stage); Assert.Equal(InitialMatcher.SymbolInitial, session.SearchInitial); Assert.Null(session.ActiveCategoryId);
        Assert.True(session.Search('w')); Assert.Equal('W', session.SearchInitial);
        Assert.True(session.Search(InitialMatcher.SymbolInitial)); Assert.True(session.Search(InitialMatcher.SymbolInitial));
        session.Back(); Assert.Equal(LauncherStage.Overview, session.Stage); Assert.Null(session.SearchInitial);
        Assert.True(session.Search(InitialMatcher.SymbolInitial)); session.Hide();
        Assert.Equal(LauncherStage.Hidden, session.Stage); Assert.Null(session.SearchInitial); Assert.Null(session.ActiveCategoryId);
        session.Open(); Assert.Equal(LauncherStage.Overview, session.Stage); Assert.Null(session.SearchInitial);
    }

    [Fact]
    public void ExpandedCategoryRejectsSearchWithoutChangingItsContext()
    {
        var session = new LauncherSession(); session.Open(); Assert.True(session.Expand("tools"));
        Assert.False(session.Search(InitialMatcher.SymbolInitial)); Assert.False(session.Search('A'));
        Assert.Equal(LauncherStage.Category, session.Stage); Assert.Equal("tools", session.ActiveCategoryId); Assert.Null(session.SearchInitial);
        session.Back(); Assert.True(session.Search(InitialMatcher.SymbolInitial));
    }

    [Theory]
    [InlineData('1')]
    [InlineData(':')]
    [InlineData('；')]
    [InlineData(' ')]
    [InlineData('ſ')]
    [InlineData('中')]
    public void InvalidInitialLeavesExistingSearchUnchanged(char initial)
    {
        var session = new LauncherSession(); session.Open(); Assert.True(session.Search(InitialMatcher.SymbolInitial));
        Assert.False(session.Search(initial));
        Assert.Equal(LauncherStage.Search, session.Stage); Assert.Equal(InitialMatcher.SymbolInitial, session.SearchInitial);
        Assert.False(InitialMatcher.Matches("7-Zip", initial));
    }
}
