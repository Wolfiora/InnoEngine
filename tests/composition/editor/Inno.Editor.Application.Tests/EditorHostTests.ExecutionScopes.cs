using System;
using System.Threading;
using Xunit;
using Inno.Core.Execution;
using Inno.Editor.Application;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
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
    public void HostStartupFailureKeepsItsRetryableOwner()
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
            createScriptModuleSource = defaults.createScriptModuleSource,
            composeServices = composition =>
            {
                _ = composition.resources.Own(resource);
                cancellation.Cancel();
                return [];
            }
        };
        Assert.Throws<OperationCanceledException>(() => EditorHost.Open(options, resources, cancellation.Token));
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
            createScriptModuleSource = defaults.createScriptModuleSource,
            composeServices = composition =>
            {
                _ = composition.resources.Own(resource);
                throw startupFailure;
            }
        };

        Assert.Same(
            startupFailure,
            Assert.Throws<InvalidOperationException>(() => EditorHost.Open(options, resources))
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
            createScriptModuleSource = defaults.createScriptModuleSource,
            composeServices = _ =>
            {
                cancellation.Cancel();
                return [];
            }
        };
        Assert.Throws<OperationCanceledException>(() => EditorHost.Open(options, resources, cancellation.Token));
        resources.Dispose();
        using EditorHost reopened = OpenTestHost(CreateOptions());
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
