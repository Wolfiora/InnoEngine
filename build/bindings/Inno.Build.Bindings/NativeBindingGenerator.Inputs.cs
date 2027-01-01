using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;

namespace Inno.Build.Bindings;

/// <summary>
/// Provides preparation input planning for the shared binding generator without producing generated artifacts.
/// </summary>
public sealed partial class NativeBindingGenerator
{
    private readonly BindingInputPlanning m_bindingInputPlanning = new();

    /// <summary>
    /// Computes the maintenance input identity without generating any binding files.
    /// </summary>
    /// <param name="context">
    /// The checkout and resolved target tools for this operation.
    /// </param>
    /// <param name="request">
    /// The target and component definitions whose inputs must be resolved.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels configuration resolution and input hashing.
    /// </param>
    /// <returns>
    /// The identity of the requested generation inputs, independent of existing output files.
    /// </returns>
    /// <exception cref="System.NotSupportedException">
    /// Configuration inheritance uses a remote input without local build ownership.
    /// </exception>
    /// <exception cref="System.InvalidOperationException">
    /// A required tool or extension input cannot be resolved.
    /// </exception>
    /// <exception cref="System.OperationCanceledException">
    /// The operation was canceled.
    /// </exception>
    public ValueTask<string> ComputeInputFingerprintAsync(
        NativeBuildContext context,
        NativeBindingGenerationRequest request,
        CancellationToken cancellationToken
    ) => m_bindingInputPlanning.ComputeAsync(context, request, m_profile, cancellationToken);
}
