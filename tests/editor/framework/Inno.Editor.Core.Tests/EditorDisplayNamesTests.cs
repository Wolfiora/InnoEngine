using Xunit;

namespace Inno.Editor.Core.Tests;

public sealed class EditorDisplayNamesTests
{
    [Theory]
    [InlineData("drawMode", "Draw Mode")]
    [InlineData("pixelsPerUnit", "Pixels Per Unit")]
    [InlineData("flipX", "Flip X")]
    public void PropertyIdentifiersBecomeReadableLabels(
        string identifier,
        string expected
    ) => Assert.Equal(expected, EditorDisplayNames.Nicify(identifier));
}
