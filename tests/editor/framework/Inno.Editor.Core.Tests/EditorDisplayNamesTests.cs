using Xunit;

namespace Inno.Editor.Core.Tests;

public sealed class EditorDisplayNamesTests
{
    private readonly EditorDisplayNames m_editorDisplayNames = new();

    [Theory]
    [InlineData("drawMode", "Draw Mode")]
    [InlineData("pixelsPerUnit", "Pixels Per Unit")]
    [InlineData("flipX", "Flip X")]
    public void PropertyIdentifiersBecomeReadableLabels(
        string identifier,
        string expected
    ) => Assert.Equal(expected, m_editorDisplayNames.Nicify(identifier));
}
