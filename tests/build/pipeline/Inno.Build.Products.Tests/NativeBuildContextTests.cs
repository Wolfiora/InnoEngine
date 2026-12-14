using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Distribution.Standard;
using Inno.Build.Products.Standard;
using Inno.Build.Toolchains;
using Inno.Core.IO;
using Inno.Testing.Source;

namespace Inno.Build.Products.Tests;

public sealed class NativeBuildContextTests : IDisposable
{
    private readonly NativeBuildFingerprint m_nativeBuildFingerprint = new();
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoNativeBuildTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }

    [Fact]
    public void SelectedCheckoutOwnsIntermediatesEvenWhenTheToolRunsFromAnotherCheckout()
    {
        CreateCheckout();
        string owner = Path.Combine(m_root, "build", "toolchains", "Inno.Build.Toolchains");
        Directory.CreateDirectory(owner);
        File.WriteAllText(Path.Combine(owner, "Inno.Build.Toolchains.csproj"), "<Project />");
        var context = new NativeBuildContext(m_root, "release");

        Assert.Equal(new PhysicalPathResolver().Resolve(m_root), context.engineRoot);
        Assert.Equal("release", context.configuration);
        Assert.Equal(
            Path.Combine(context.engineRoot, "build", "toolchains", "Inno.Build.Toolchains", "obj", "native"),
            context.GetNativeBuildRoot(
                new NativeComponentDescriptor(
                    "fixture",
                    "build/toolchains/Inno.Build.Toolchains/Inno.Build.Toolchains.csproj",
                    "build/toolchains/Inno.Build.Toolchains/Inno.Build.Toolchains.csproj"
                )
            )
        );
        Assert.NotEqual(TestRepository.GetRoot(typeof(NativeBuildContextTests).Assembly), context.engineRoot);
        Assert.False(Directory.Exists(Path.Combine(owner, "obj")));
    }

    [Fact]
    public void ContextRejectsMissingCheckoutAndUnsupportedConfiguration()
    {
        Assert.Throws<DirectoryNotFoundException>(() => new NativeBuildContext(m_root, "release"));
        Assert.Throws<ArgumentException>(() => new NativeBuildContext(string.Empty, "release"));
        CreateCheckout();
        Assert.Throws<ArgumentException>(() => new NativeBuildContext(m_root, "Release"));
        Assert.Throws<ArgumentException>(() => new NativeBuildContext(m_root, "custom"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanceledBuildDoesNotStartAComponentOrCreateIntermediates(bool editor)
    {
        CreateCheckout();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var context = new NativeBuildContext(m_root, "debug");

        var products = new BuildTestProducts();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => (
            editor
            ? new ComponentNativeProductExecutor().BuildAsync(context, products.Editor(), cancellation.Token)
            : new ComponentNativeProductExecutor().BuildAsync(context, products.Player(), cancellation.Token)
        ));

        Assert.Single(Directory.EnumerateFileSystemEntries(m_root));
    }

    [Fact]
    public async Task UnresolvedToolchainsFailBeforeIntermediatesOrSourceDiscovery()
    {
        CreateCheckout();
        var context = new NativeBuildContext(m_root, "release");
        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ComponentNativeProductExecutor().BuildAsync(context, new BuildTestProducts().Player(), CancellationToken.None)
        );
        Assert.Contains("explicit target toolchain", failure.Message, StringComparison.Ordinal);
        Assert.Single(Directory.EnumerateFileSystemEntries(m_root));
    }

    private void CreateCheckout()
    {
        Directory.CreateDirectory(m_root);
        File.WriteAllText(Path.Combine(m_root, "InnoEngine.sln"), string.Empty);
    }
}
