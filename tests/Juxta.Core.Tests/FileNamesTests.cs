using Juxta.Core;

namespace Juxta.Core.Tests;

public class FileNamesTests
{
    [Theory]
    [InlineData("", "a.cfg", "b.cfg", "a.cfg vs b.cfg")]
    [InlineData("  CHG0012345 ", "a", "b", "CHG0012345")]
    [InlineData("core1: 10.0.0.0/8 <pre>", "a", "b", "core1- 10.0.0.0-8 -pre-")]
    [InlineData(" ..hidden. ", "a", "b", "hidden")]
    [InlineData("con", "a", "b", "_con")]
    [InlineData("Com1.txt", "a", "b", "_Com1.txt")]
    [InlineData("console", "a", "b", "console")]
    [InlineData("...", "a", "b", "Comparison")]
    public void Suggests(string note, string left, string right, string name) =>
        Assert.Equal(name, FileNames.Suggest(note, left, right));

    [Fact]
    public void LongNamesAreCutAtASpace()
    {
        Assert.Equal(new string('a', 50), FileNames.Suggest(new string('a', 50) + " " + new string('b', 50), "", ""));
        Assert.Equal(new string('a', 80), FileNames.Suggest(new string('a', 100), "", ""));
        Assert.Equal(new string('a', 79), FileNames.Suggest(new string('a', 79) + "📍📍", "", ""));
    }
}
