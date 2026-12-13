using System;
using System.IO;
using Xunit;
using Inno.Editor.Interactive;

namespace Inno.Editor.Interactive.Tests;

public sealed class EditorCommandLineOptionsTests
{
    [Fact]
    public void DependencySelectionRemainsExplicitAndCannotFallBackToSourcePreparation()
    {
        string selection = Path.Combine(Path.GetTempPath(), "selection.json");
        Assert.Equal(selection, new EditorCommandLineOptions(["project", "--native-dependencies", selection]).nativeDependencies);
        Assert.Null(new EditorCommandLineOptions(["project"]).nativeDependencies);
        Assert.Throws<ArgumentException>(() => new EditorCommandLineOptions(["project", "--native-dependencies", "relative.json"]));
        Assert.Throws<ArgumentException>(() => new EditorCommandLineOptions(["project", "--native-dependencies", string.Empty]));
        Assert.Throws<ArgumentException>(
            () => new EditorCommandLineOptions(["project", "--native-dependencies", selection, "--native-dependencies", selection])
        );
    }

    [Fact]
    public void HiddenStartupUsesTheSameBoundedProductOptions()
    {
        var options = new EditorCommandLineOptions(["project", "--window-visible", "false", "--smoke-frames", "60"]);
        Assert.False(options.windowVisible);
        Assert.Equal(60, options.smokeFrameLimit);
        Assert.True(new EditorCommandLineOptions(["project"]).windowVisible);
    }

    [Theory]
    [InlineData("maybe")]
    [InlineData("")]
    public void InvalidVisibilityIsRejectedBeforeComposition(string value)
        => Assert.Throws<ArgumentException>(() => new EditorCommandLineOptions(["project", "--window-visible", value]));

    [Fact]
    public void RepeatedVisibilityIsRejectedBeforeComposition()
        => Assert.Throws<ArgumentException>(
            () => new EditorCommandLineOptions(["project", "--window-visible", "false", "--window-visible", "true"])
        );
}
