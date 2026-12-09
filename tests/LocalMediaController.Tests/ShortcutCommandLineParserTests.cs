using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class ShortcutCommandLineParserTests
{
    [Fact]
    public void TryParse_ParsesQuotedExecutableWithArguments()
    {
        var parsed = ShortcutCommandLineParser.TryParse("\"C:\\Tools\\script.cmd\" --flag value", out var executable, out var arguments, out var error);

        Assert.True(parsed);
        Assert.Equal(string.Empty, error);
        Assert.Equal("C:\\Tools\\script.cmd", executable);
        Assert.Equal("--flag value", arguments);
    }

    [Fact]
    public void TryParse_ParsesUnquotedExecutableWithoutArguments()
    {
        var parsed = ShortcutCommandLineParser.TryParse("notepad.exe", out var executable, out var arguments, out var error);

        Assert.True(parsed);
        Assert.Equal(string.Empty, error);
        Assert.Equal("notepad.exe", executable);
        Assert.Equal(string.Empty, arguments);
    }

    [Fact]
    public void TryParse_RejectsUnterminatedQuotedExecutable()
    {
        var parsed = ShortcutCommandLineParser.TryParse("\"C:\\Tools\\script.cmd --flag", out _, out _, out var error);

        Assert.False(parsed);
        Assert.Contains("Unterminated", error, StringComparison.OrdinalIgnoreCase);
    }
}
