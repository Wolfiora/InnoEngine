using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Cli;

namespace Inno.Build.Cli.Integration.Tests;

public sealed class DevelopmentEntryCommandTests
{
    private readonly BuildApplication m_buildApplication = new();

    [Theory]
    [InlineData("rebuild")]
    [InlineData("engine")]
    [InlineData("editor", "--clean", "true")]
    [InlineData("editor", "--clean", "--clean")]
    [InlineData("editor", "--configuration")]
    [InlineData("editor", "--target", "one", "--target", "two")]
    [InlineData("support-pack", "--clean")]
    [InlineData("editor", "--dry-run")]
    [InlineData("editor", "--unrecognized", "value")]
    public async Task InvalidCommandsFailBeforeSdkDiscoveryOrCleanup(params string[] arguments) => Assert.Equal(
        1,
        await m_buildApplication.RunAsync(arguments, CancellationToken.None)
    );

    [Fact]
    public async Task CancellationReturnsBeforeCreatingBuildState()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Equal(2, await m_buildApplication.RunAsync(["editor", "--clean"], cancellation.Token));
    }
}
