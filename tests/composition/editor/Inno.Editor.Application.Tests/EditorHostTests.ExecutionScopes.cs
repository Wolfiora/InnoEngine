using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter;
using Inno.Adapter.Audio;
using Inno.Adapter.Input;
using Inno.Adapter.Platform;
using Inno.Adapter.Presentation;
using Inno.Adapter.Rendering;
using Inno.Adapter.Storage;
using Inno.Adapter.Text;
using Inno.Adapter.UI;
using Inno.Assets;
using Inno.Core.Execution;
using Inno.Core.Settings;
using Inno.Editor.Application;
using Inno.Editor.Automation;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void SessionsListRunsWithoutHeadlessComposition()
    {
        string discoveryDirectory = Path.Combine(m_project, "EmptySessions");
        var output = new StringWriter();
        var error = new StringWriter();

        int result = EditorHeadlessApplication.Run(
            ["sessions", "list", "--discovery", discoveryDirectory],
            null,
            new StringReader(string.Empty),
            output,
            error
        );

        Assert.Equal(0, result);
        Assert.Empty(output.ToString());
        Assert.Empty(error.ToString());
    }

    [Fact]
    public void MissingAttachedSessionFailsWithoutHeadlessComposition()
    {
        string discoveryDirectory = Path.Combine(m_project, "EmptySessions");
        var output = new StringWriter();
        var error = new StringWriter();

        int result = EditorHeadlessApplication.Run(
            ["attach", "--session", Guid.NewGuid().ToString("D"), "--stdio", "--discovery", discoveryDirectory],
            null,
            new StringReader(string.Empty),
            output,
            error
        );

        Assert.Equal(1, result);
        Assert.Contains("selected Editor session has no discovery record", error.ToString());
        Assert.Empty(output.ToString());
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
    public void CliOwnerKeepsHostScopesAcrossAsynchronousPreparation()
    {
        string discoveryDirectory = Path.Combine(m_project, "Automation");
        var output = new StringWriter();
        var error = new StringWriter();
        PendingRetirementCliSession? pendingOwner = null;

        IEditorCliSession OpenProject(
            EditorCliHostRequest request,
            CancellationToken cancellationToken
        ) {
            EditorHost host = OpenTestHost(CreateOptions(automationDiscoveryDirectory: request.discoveryDirectory));
            pendingOwner = new PendingRetirementCliSession(new TestCliSession(host, request.discoveryDirectory));
            return pendingOwner;
        }

        int result = EditorCliApplication.Run(
            ["run", "--project", m_project, "--discovery", discoveryDirectory, "--stdio"],
            OpenProject,
            new StringReader(string.Empty),
            output,
            error
        );

        Assert.True(result == 0, error.ToString());
        Assert.NotNull(pendingOwner);
        Assert.Equal(2, pendingOwner.disposeAttempts);
    }

    [Fact]
    public void HeadlessLocalSessionCancellationReleasesProjectOwnership()
    {
        using var cancellation = new CancellationTokenSource();
        EditorHostOptions defaults = CreateOptions();
        var options = new EditorHeadlessOptions
        {
            createAdapterCatalog = static _ => new UnusedAuthoringAdapterCatalog(),
            adapters = new AdapterSelection(),
            createOffscreenDevice = () =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            },
            keyboard = defaults.keyboard,
            createEngineHost = defaults.createEngineHost,
            createScriptModuleSource = (
                _,
                deployment
            ) => defaults.createScriptModuleSource(deployment)
        };
        var error = new StringWriter();

        int result = EditorHeadlessApplication.Run(
            ["run", "--project", m_project, "--discovery", Path.Combine(m_project, "Automation"), "--stdio"],
            options,
            new StringReader(string.Empty),
            new StringWriter(),
            error,
            cancellation.Token
        );

        Assert.True(result == 2, error.ToString());
        Assert.Contains("Editor command canceled", error.ToString());
        using EditorHost reopened = OpenTestHost(CreateOptions());
    }

    [Fact]
    public void CliPreservesPreparationAndShutdownFailures()
    {
        string discoveryDirectory = Path.Combine(m_project, "Automation");
        var error = new StringWriter();

        int result = EditorCliApplication.Run(
            ["run", "--project", m_project, "--discovery", discoveryDirectory, "--stdio"],
            static (
                _,
                _
            ) => new FailingCliSession(),
            new StringReader(string.Empty),
            new StringWriter(),
            error
        );

        Assert.Equal(1, result);
        Assert.Contains("preparation failed", error.ToString());
        Assert.Contains("shutdown failed", error.ToString());
    }

    private sealed class PendingRetirementCliSession(IEditorCliSession owner) : IEditorCliSession
    {
        public int disposeAttempts { get; private set; }

        public EditorAutomationSession session => owner.session;

        public Task PrepareAsync(CancellationToken cancellationToken) => owner.PrepareAsync(cancellationToken);

        public void Update(float deltaTime) => owner.Update(deltaTime);

        public void Dispose()
        {
            disposeAttempts++;
            if (disposeAttempts == 1)
            {
                throw new RetirementPendingException("The local host still owns resources to retire.");
            }
            owner.Dispose();
        }
    }

    private sealed class UnusedAuthoringAdapterCatalog : IAuthoringAdapterCatalog
    {
        public IPlatformBackendFactory platform => throw new NotSupportedException();
        public IInputBackendFactory input => throw new NotSupportedException();
        public IStorageBackendFactory storage => throw new NotSupportedException();
        public IRenderingBackendFactory rendering => throw new NotSupportedException();
        public IAudioBackendFactory audio => throw new NotSupportedException();
        public ITextBackendFactory text => throw new NotSupportedException();
        public IUIBackendFactory ui => throw new NotSupportedException();
        public IRenderingAuthoringBackendFactory renderingAuthoring => throw new NotSupportedException();
        public IPresentationBackendFactory presentation => throw new NotSupportedException();
    }

    private sealed class FailingCliSession : IEditorCliSession
    {
        public EditorAutomationSession session => throw new InvalidOperationException("The session must not be observed.");

        public Task PrepareAsync(CancellationToken cancellationToken)
            => Task.FromException(new InvalidOperationException("preparation failed"));

        public void Update(float deltaTime) {}

        public void Dispose() => throw new InvalidOperationException("shutdown failed");
    }

    private sealed class TestCliSession(
        EditorHost host,
        string discoveryDirectory
    ) : IEditorCliSession
    {
        private EditorAutomationSession? m_session;

        public EditorAutomationSession session
            => m_session ?? throw new InvalidOperationException("The local endpoint has not completed preparation.");

        public async Task PrepareAsync(CancellationToken cancellationToken)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            host.Update(0.01f);
            m_session = EditorAutomationSessions.Discover(discoveryDirectory).Single();
        }

        public void Update(float deltaTime) => host.Update(deltaTime);

        public void Dispose() => host.Dispose();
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
