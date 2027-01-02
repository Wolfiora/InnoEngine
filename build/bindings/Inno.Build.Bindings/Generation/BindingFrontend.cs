using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BGCS.Core.Plugins;
using BGCS.Core.Ports;
using BGCS.Core.Requests;

namespace Inno.Build.Bindings;

internal sealed class BindingFrontend : IIsolatedFrontend
{
    private readonly IIsolatedFrontend m_worker;

    internal BindingFrontend(IIsolatedFrontend worker)
    {
        m_worker = worker;
    }

    /// <inheritdoc/>
    public string parserIdentity => m_worker.parserIdentity;

    /// <inheritdoc/>
    public FrontendExecutionIdentity CaptureExecutionIdentity(CancellationToken cancellationToken)
        => m_worker.CaptureExecutionIdentity(cancellationToken);

    /// <inheritdoc/>
    public ValueTask<WorkerPluginCapture> CapturePluginInputsAsync(
        FrontendRequest request,
        CancellationToken cancellationToken
    ) => m_worker.CapturePluginInputsAsync(request, cancellationToken);

    /// <summary>
    /// Maps public sysroot headers to stable logical paths before preparing the parser cache.
    /// </summary>
    /// <param name="request">
    /// The selected target and its original source mappings.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels header enumeration and parser preparation.
    /// </param>
    /// <returns>
    /// The isolated worker preparation with the target's logical source identities.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// The operation was canceled.
    /// </exception>
    public ValueTask<FrontendPreparation> PrepareAsync(
        FrontendRequest request,
        CancellationToken cancellationToken
    ) {
        if (request.target.toolchain.sysRoot is not { } root)
        {
            return m_worker.PrepareAsync(request, cancellationToken);
        }
        // Anonymous SDK types use their source location for both type identity and managed naming.
        // Map the SDK's public include tree before BGCS computes the parser cache identity.
        string include = Path.Combine(root, "include");
        if (!Directory.Exists(include))
        {
            return m_worker.PrepareAsync(request, cancellationToken);
        }
        ImmutableDictionary<string, string>.Builder mappings = request.sourcePathMappings.ToBuilder();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };
        foreach (string header in Directory.EnumerateFiles(include, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            mappings.Add(header, "sysroot/" + Path.GetRelativePath(root, header).Replace('\\', '/'));
        }
        return m_worker.PrepareAsync(request with { sourcePathMappings = mappings.ToImmutable() }, cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask<FrontendResult> ParseAsync(
        FrontendRequest request,
        CancellationToken cancellationToken
    ) => m_worker.ParseAsync(request, cancellationToken);
}
