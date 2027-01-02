using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;

namespace Inno.Build.Bindings;

/// <summary>
/// Executes the shared facade-to-C-to-managed binding workflow independently of MSBuild.
/// </summary>
public sealed partial class NativeBindingGenerator : INativeBindingGenerator
{
    private readonly NativeBindingProfile m_profile;

    /// <summary>
    /// Creates a generator that obtains target tools and input ownership from each build operation.
    /// </summary>
    /// <param name="profile">
    /// The explicitly registered target profile.
    /// </param>
    public NativeBindingGenerator(NativeBindingProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        m_profile = profile;
    }

    /// <summary>
    /// Builds or checks the requested component set using this maintenance profile.
    /// </summary>
    /// <param name="context">
    /// The checkout and frozen target tools used for generation.
    /// </param>
    /// <param name="request">
    /// Explicit target, component closure, configuration and candidate cache policy.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels work and drains active generation processes.
    /// </param>
    /// <returns>
    /// The complete set of owned candidate leases. Dispose it after staging or comparison.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The context or request is missing.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A required tool is unavailable or an input changed during generation.
    /// </exception>
    /// <exception cref="System.IO.InvalidDataException">
    /// The configuration or generated artifacts are invalid.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The operation was canceled.
    /// </exception>
    public async ValueTask<NativeBindingGenerationResult> GenerateAsync(
        NativeBuildContext context,
        NativeBindingGenerationRequest request,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        using var operation = new BindingGenerationOperation(context, request, m_profile, m_bindingInputPlanning);
        return await operation.ExecuteAsync(cancellationToken).ConfigureAwait(false);
    }
}
