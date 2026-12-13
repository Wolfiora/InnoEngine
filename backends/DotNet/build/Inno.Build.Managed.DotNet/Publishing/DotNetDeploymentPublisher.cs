using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;

namespace Inno.Build.Managed.DotNet;

internal sealed class DotNetDeploymentPublisher(
    string hostPath,
    IToolchainWorkspaceProvider workspaces
) {
    private readonly DotNetPublishExecutor m_executor = new();

    internal async ValueTask<ManagedDeploymentResult> PublishAsync(
        ManagedDeploymentID id,
        ManagedDeploymentCapabilities capabilities,
        ManagedDeploymentRequest request,
        IReadOnlyList<string> properties,
        CancellationToken cancellationToken
    ) {
        var dotNetSdkResolver = new DotNetSdkResolver();
        ArgumentNullException.ThrowIfNull(request);
        if (!capabilities.runtimeIdentifiers.Contains(request.runtimeIdentifier, StringComparer.Ordinal))
        {
            throw new InvalidOperationException($"Managed deployment '{id}' does not support '{request.runtimeIdentifier}'.");
        }
        DotNetSdkDescriptor sdk = await dotNetSdkResolver.ResolveAsync(
            hostPath,
            request.projectPath,
            cancellationToken
        ).ConfigureAwait(false);
        return await m_executor.PublishAsync(
            new DotNetPublishRequest(sdk, id, request, properties, workspaces),
            cancellationToken
        ).ConfigureAwait(false);
    }
}
