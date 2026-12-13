using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Assets;
using Inno.Core.Execution;
using Inno.Core.Settings;
using Inno.Editor.Application;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void ProductExposesProjectBindingsOnlyDuringExecution()
    {
        using var resources = new LifetimeScope();
        using EditorProductSession product = EditorProductSession.Open(CreateOptions(), resources);
        Assert.Throws<InvalidOperationException>(() => AssetExecutionContext.current);
        Assert.Throws<InvalidOperationException>(() => ProjectSettingsExecutionContext.current);
        using (product.EnterExecutionScope())
        {
            Assert.Same(product.project.settings, ProjectSettingsExecutionContext.current);
            IAssetLookup assets = AssetExecutionContext.current;
            using (product.EnterExecutionScope())
            {
                Assert.Same(assets, AssetExecutionContext.current);
            }
            Assert.Same(assets, AssetExecutionContext.current);
        }
        Assert.Throws<InvalidOperationException>(() => AssetExecutionContext.current);
        Assert.Throws<InvalidOperationException>(() => ProjectSettingsExecutionContext.current);
    }

    [Fact]
    public async Task ProductOwnsThePrivateWorkerSupervisorUntilProjectClose()
    {
        Guid buildID = Guid.NewGuid();
        EditorHostOptions defaults = CreateOptions();
        ScriptExecutionSupervisor? composed = null;
        var options = new EditorHostOptions
        {
            projectDirectory = defaults.projectDirectory,
            dotnetHost = defaults.dotnetHost,
            keyboard = defaults.keyboard,
            createEngineHost = defaults.createEngineHost,
            executionWorker = new EditorExecutionWorkerLaunch(
                buildID,
                static _ => throw new InvalidOperationException("Opening a project must not launch a worker.")
            ),
            composeServices = composition =>
            {
                composed = composition.execution;
                return [];
            }
        };
        using var resources = new LifetimeScope();
        ScriptExecutionSupervisor supervisor;
        using (EditorProductSession product = EditorProductSession.Open(options, resources))
        {
            supervisor = Assert.IsType<ScriptExecutionSupervisor>(product.execution);
            Assert.Same(supervisor, composed);
        }
        var identity = new ScriptExecutionIdentity(buildID, Guid.NewGuid(), 1);
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => supervisor.StageAsync(
                identity,
                new LifetimeScope(),
                static (
                    _,
                    _
                ) => Task.CompletedTask
            ).AsTask()
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReloadActivationFollowsTheProductFrameBoundaryPolicy(bool deferReloads)
    {
        using var resources = new LifetimeScope();
        using EditorProductSession product = EditorProductSession.Open(
            CreateOptions(deferReloadsToFrameBoundary: deferReloads),
            resources
        );
        bool activated = false;
        product.reloads.AtFrameBoundary(() => activated = true);
        Assert.Equal(!deferReloads, activated);
        product.DrainFrameBoundary();
        Assert.True(activated);
    }

    [Fact]
    public void ProductWithoutAudioRejectsAudioScopeEntry()
    {
        var resources = new LifetimeScope();
        using EditorProductSession product = EditorProductSession.Open(CreateOptions(), resources);

        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(
            () => product.EnterAudioExecutionScope()
        );

        Assert.Contains("does not provide an audio execution owner", failure.Message);
    }

    [Fact]
    public void ProductStartupCancellationKeepsItsRetryableOwner()
    {
        using var cancellation = new CancellationTokenSource();
        EditorHostOptions defaults = CreateOptions();
        var resources = new LifetimeScope();
        var resource = new FailingResource();

        var options = new EditorHostOptions()
        {
            projectDirectory = defaults.projectDirectory,
            dotnetHost = defaults.dotnetHost,
            keyboard = defaults.keyboard,
            createEngineHost = defaults.createEngineHost,
            composeServices = composition =>
            {
                _ = composition.resources.Own(resource);
                cancellation.Cancel();
                return [];
            }
        };
        Assert.Throws<OperationCanceledException>(() => EditorProductSession.Open(options, resources, cancellation.Token));
        Assert.Throws<RetirementPendingException>(resources.Dispose);
        resources.Dispose();
        Assert.Equal(2, resource.disposeAttempts);
    }

    [Fact]
    public void ProductStartupFailureKeepsItsRetryableOwner()
    {
        EditorHostOptions defaults = CreateOptions();
        var resources = new LifetimeScope();
        var startupFailure = new InvalidOperationException("product startup failure");
        var resource = new FailingResource();
        var options = new EditorHostOptions()
        {
            projectDirectory = defaults.projectDirectory,
            dotnetHost = defaults.dotnetHost,
            keyboard = defaults.keyboard,
            createEngineHost = defaults.createEngineHost,
            composeServices = composition =>
            {
                _ = composition.resources.Own(resource);
                throw startupFailure;
            }
        };

        Assert.Same(
            startupFailure,
            Assert.Throws<InvalidOperationException>(() => EditorProductSession.Open(options, resources))
        );
        Assert.Throws<RetirementPendingException>(resources.Dispose);
        resources.Dispose();
        Assert.Equal(2, resource.disposeAttempts);
    }

    [Fact]
    public void ProductStartupCancellationReleasesProjectOwnership()
    {
        using var cancellation = new CancellationTokenSource();
        EditorHostOptions defaults = CreateOptions();
        using var resources = new LifetimeScope();
        var options = new EditorHostOptions
        {
            projectDirectory = defaults.projectDirectory,
            dotnetHost = defaults.dotnetHost,
            keyboard = defaults.keyboard,
            createEngineHost = defaults.createEngineHost,
            composeServices = _ =>
            {
                cancellation.Cancel();
                return [];
            }
        };
        Assert.Throws<OperationCanceledException>(() => EditorProductSession.Open(options, resources, cancellation.Token));
        resources.Dispose();
        using var reopenedResources = new LifetimeScope();
        using EditorProductSession reopened = EditorProductSession.Open(CreateOptions(), reopenedResources);
    }

    private sealed class FailingResource : IDisposable
    {
        public int disposeAttempts { get; private set; }

        public void Dispose()
        {
            disposeAttempts++;
            if (disposeAttempts == 1)
            {
                throw new RetirementPendingException("rollback cleanup is pending");
            }
        }
    }
}
