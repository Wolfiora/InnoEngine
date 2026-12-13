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

    /// <exception cref="System.NotSupportedException">
    /// Configuration inheritance uses a remote input without local build ownership.
    /// </exception>
    /// <inheritdoc/>
    public ValueTask<string> ComputeInputFingerprintAsync(
        NativeBuildContext context,
        NativeBindingGenerationRequest request,
        CancellationToken cancellationToken
    ) => m_bindingInputPlanning.ComputeAsync(context, request, m_profile, cancellationToken);
}
