using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Toolchains.Integration.Tests;

public sealed class ProductNativePreparationTests : IDisposable
{
    private readonly BuildArtifactWriteLease.Source m_buildArtifactWriteLeaseSource = new();
    private readonly NativeArtifactPublisher m_nativeArtifactPublisher = new();
    private readonly NativeBuildInput.Resolver m_nativeBuildInputResolver = new();
    private readonly ProductNativePreparation m_productNativePreparation = new();

    private readonly string m_root = Path.Combine(
        new PhysicalPathResolver().Resolve(Path.GetTempPath()),
        "InnoPreparedNative",
        Guid.NewGuid().ToString("N")
    );

    private readonly NativeComponentDescriptor m_owner = new("fixture", "component/Fixture.csproj", "component/Fixture.csproj");
    private int m_productions;

    public ProductNativePreparationTests()
    {
        Directory.CreateDirectory(Path.Combine(m_root, "component"));
        Directory.CreateDirectory(Path.Combine(m_root, "Source"));
        File.WriteAllText(Path.Combine(m_root, "InnoEngine.sln"), string.Empty);
        File.WriteAllText(Path.Combine(m_root, "component", "Fixture.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(m_root, "Source", "source.h"), "first");
        File.WriteAllText(Path.Combine(m_root, "sdk-tool"), "tool-a");
    }

    [Fact]
    public void DuplicateProtectionFailsBeforeOwnershipTransfers()
    {
        using var owner = new CancellationTokenSource();
        var generations = new Dictionary<string, NativeBindingGenerationDescriptor>();
        Assert.Throws<ArgumentException>(() => new NativeBindingGenerationResult(generations, [owner, owner]));
        owner.Cancel();
        Assert.True(owner.IsCancellationRequested);
    }

    [Fact]
    public void IndependentBindingScopesReleaseSubscriptionsBeforeProjectReopens()
    {
        using var changes = new CancellationTokenSource();
        var generations = new Dictionary<string, NativeBindingGenerationDescriptor>();
        int notifications = 0;
        NativeBindingGenerationResult Open() => new(generations, [changes.Token.Register(() => notifications++)]);

        using NativeBindingGenerationResult first = Open();
        using NativeBindingGenerationResult second = Open();
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.Count);
        Assert.Empty(second);
        second.Dispose();
        using NativeBindingGenerationResult reopened = Open();
        changes.Cancel();
        Assert.Equal(1, notifications);
        Assert.Empty(reopened);
    }

    [Fact]
    public async Task EqualRequestsAcquireIndependentReadersWithoutProducingAgain()
    {
        NativeBuildContext producer = Context();
        ProductNativeBuildPlan plan = Plan();
        string identity = await m_productNativePreparation.FreezeAsync(producer, plan);
        using ProductNativeBuildResult built = await new ComponentNativeProductExecutor().BuildAsync(
            producer,
            plan,
            CancellationToken.None
        );
        string[][] rows = Assert.IsType<string[][]>(m_productNativePreparation.Capture(producer, plan, built, identity));
        NativeBuildContext consumer = Context();
        using ProductNativeBuildResult reading = Assert.IsType<ProductNativeBuildResult>(
            await m_productNativePreparation.TryAcquireAsync(consumer, plan, rows, identity)
        );
        NativeBuildPhaseStatistics phase = Assert.Single(consumer.statistics.phases);
        Assert.Equal("prepared-consumer", phase.phase);
        Assert.Equal(2, phase.files);
        Assert.Equal(11, phase.bytes);
        Assert.True(phase.reusedReads > 0);
        built.Dispose();
        Assert.Throws<ObjectDisposedException>(() => built[0]);
        Assert.Throws<ObjectDisposedException>(() => built.bindingGenerations);
        Assert.Equal("result", File.ReadAllText(reading[0].files.Single()));
        Assert.Equal(1, m_productions);
        using var cancellation = new CancellationTokenSource();
        Task<BuildArtifactWriteLease> waiting = m_buildArtifactWriteLeaseSource.AcquireAsync(
            reading[0].directory,
            Path.Combine(m_root, "artifacts", "native"),
            cancellation.Token
        ).AsTask();
        Assert.False(waiting.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("membership")]
    [InlineData("sdk")]
    [InlineData("configuration")]
    [InlineData("target")]
    public async Task FrozenIdentityChangesWithEveryDeclaredInput(string changed)
    {
        NativeBuildContext before = Context();
        string original = await m_productNativePreparation.FreezeAsync(before, Plan());
        if (changed == "source")
        {
            string path = Path.Combine(m_root, "Source", "source.h");
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path, "other");
            File.SetLastWriteTimeUtc(path, timestamp);
        }
        else if (changed == "membership")
        {
            File.WriteAllText(Path.Combine(m_root, "Source", "added.h"), "new");
        }
        else if (changed == "sdk")
        {
            File.WriteAllText(Path.Combine(m_root, "sdk-tool"), "tool-b");
        }
        NativeBuildContext after = Context(
            changed == "configuration" ? "release" : "debug",
            changed == "target" ? "other-target" : "fixture-target"
        );
        Assert.NotEqual(original, await m_productNativePreparation.FreezeAsync(after, Plan()));
    }

    [Theory]
    [InlineData("source")]
    [InlineData("membership")]
    [InlineData("sdk")]
    [InlineData("configuration")]
    [InlineData("target")]
    [InlineData("recipe")]
    [InlineData("product")]
    public async Task ConsumerRejectsChangedInputsWithoutASeparatePreliminaryFreeze(string changed)
    {
        NativeBuildContext producer = Context();
        ProductNativeBuildPlan plan = Plan();
        string identity = await m_productNativePreparation.FreezeAsync(producer, plan);
        using ProductNativeBuildResult built = await new ComponentNativeProductExecutor().BuildAsync(
            producer,
            plan,
            CancellationToken.None
        );
        string[][] rows = m_productNativePreparation.Capture(producer, plan, built, identity)!;
        built.Dispose();
        if (changed is "source" or "sdk")
        {
            string path = Path.Combine(m_root, changed == "source" ? "Source/source.h" : "sdk-tool");
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path, changed == "source" ? "other" : "tool-b");
            File.SetLastWriteTimeUtc(path, timestamp);
        }
        else if (changed == "membership")
        {
            File.WriteAllText(Path.Combine(m_root, "Source", "added.h"), "new");
        }
        NativeBuildContext consumer = Context(
            changed == "configuration" ? "release" : "debug",
            changed == "target" ? "other-target" : "fixture-target"
        );
        ProductNativeBuildPlan current = changed == "product"
                                         ? new ProductNativeBuildPlan("different-product", plan.steps)
                                         : changed == "recipe" ? Plan(NativeLibraryKind.Static) : plan;
        Assert.Null(await m_productNativePreparation.TryAcquireAsync(consumer, current, rows, identity));
        Assert.Equal(1, m_productions);
    }

    [Fact]
    public async Task CancellationWhileWaitingReleasesPartialConsumerProtection()
    {
        NativeBuildContext producer = Context();
        ProductNativeBuildPlan plan = Plan();
        string identity = await m_productNativePreparation.FreezeAsync(producer, plan);
        using ProductNativeBuildResult built = await new ComponentNativeProductExecutor().BuildAsync(
            producer,
            plan,
            CancellationToken.None
        );
        string[][] rows = m_productNativePreparation.Capture(producer, plan, built, identity)!;
        string directory = built[0].directory;
        built.Dispose();
        using BuildArtifactWriteLease writer = await m_buildArtifactWriteLeaseSource.AcquireAsync(
            directory,
            Path.Combine(m_root, "artifacts", "native")
        );
        using var cancellation = new CancellationTokenSource();
        Task<ProductNativeBuildResult?> pending = m_productNativePreparation.TryAcquireAsync(
            Context(),
            plan,
            rows,
            identity,
            cancellation.Token
        );
        Assert.False(pending.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        writer.Dispose();
        using ProductNativeBuildResult reading = Assert.IsType<ProductNativeBuildResult>(
            await m_productNativePreparation.TryAcquireAsync(Context(), plan, rows, identity)
        );
        Assert.Equal("result", File.ReadAllText(reading[0].files.Single()));
    }

    [Fact]
    public async Task SourceChangesWhileWaitingForProtectionRejectReuse()
    {
        NativeBuildContext producer = Context();
        ProductNativeBuildPlan plan = Plan();
        string identity = await m_productNativePreparation.FreezeAsync(producer, plan);
        using ProductNativeBuildResult built = await new ComponentNativeProductExecutor().BuildAsync(
            producer,
            plan,
            CancellationToken.None
        );
        string[][] rows = m_productNativePreparation.Capture(producer, plan, built, identity)!;
        string directory = built[0].directory;
        built.Dispose();
        NativeBuildContext consumer = Context();
        Assert.Equal(identity, await m_productNativePreparation.FreezeAsync(consumer, plan));
        using BuildArtifactWriteLease writer = await m_buildArtifactWriteLeaseSource.AcquireAsync(
            directory,
            Path.Combine(m_root, "artifacts", "native")
        );
        Task<ProductNativeBuildResult?> pending = m_productNativePreparation.TryAcquireAsync(consumer, plan, rows, identity);
        Assert.False(pending.IsCompleted);
        File.WriteAllText(Path.Combine(m_root, "Source", "source.h"), "other");
        writer.Dispose();
        Assert.Null(await pending);
    }

    [Fact]
    public async Task CorruptedPublicationAndPreCancellationCannotReturnSuccessfulReaders()
    {
        NativeBuildContext producer = Context();
        ProductNativeBuildPlan plan = Plan();
        string identity = await m_productNativePreparation.FreezeAsync(producer, plan);
        using ProductNativeBuildResult built = await new ComponentNativeProductExecutor().BuildAsync(
            producer,
            plan,
            CancellationToken.None
        );
        string[][] rows = m_productNativePreparation.Capture(producer, plan, built, identity)!;
        string output = built[0].files.Single();
        built.Dispose();
        File.WriteAllText(output, "broken");
        Assert.Null(await m_productNativePreparation.TryAcquireAsync(Context(), plan, rows, identity));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => m_productNativePreparation.TryAcquireAsync(Context(), plan, rows, identity, cancellation.Token)
        );
    }

    public void Dispose()
    {
        string parent = Path.Combine(new PhysicalPathResolver().Resolve(Path.GetTempPath()), "InnoPreparedNative")
                        + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(m_root).StartsWith(parent, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The native fixture escaped its temporary owner.");
        }
        Directory.Delete(m_root, recursive: true);
    }

    private NativeBuildContext Context(
        string configuration = "debug",
        string target = "fixture-target"
    ) => new NativeBuildContext(m_root, configuration).WithToolchain(
        new NativeToolchainSelection(
            target,
            new BuildHostDescriptor("Fixture", "fixture-cpu"),
            new Dictionary<string, string>
            {
                ["compiler"] = Path.Combine(m_root, "sdk-tool")
            },
            new Dictionary<string, string>(),
            [],
            [],
            new NativeLinkPlan(".fixture", staticLibraryExtension: ".fixture-static"),
            false
        )
    );

    private ProductNativeBuildPlan Plan(NativeLibraryKind kind = NativeLibraryKind.Shared)
        => new("fixture-product", [new ProductNativeBuildStep(
            "fixture",
            m_owner,
            new NativeComponentBuildOptions(kind),
            [],
            (
                context,
                dependencies,
                cancellation
            ) => m_nativeArtifactPublisher.PublishAsync(context, Recipe(context), async (
                owned,
                output,
                token
            ) =>
            {
                Interlocked.Increment(ref m_productions);
                await File.WriteAllTextAsync(Path.Combine(output, "result.fixture"), "result", token);
            }, cancellationToken: cancellation),
            Recipe,
            (
                path,
                target
            ) => path
        )]);

    private NativeBuildRecipe Recipe(NativeBuildContext context)
        => new(
            m_owner,
            "fixture",
            context.toolchain!.targetID,
            new[] { Path.Combine(m_root, "Source") }
                .Concat(context.toolchain.inputPaths)
                .Select(path => m_nativeBuildInputResolver.FromPath(m_root, path)),
            new[] { context.configuration }.Concat(context.toolchain.declarations)
        );
}
