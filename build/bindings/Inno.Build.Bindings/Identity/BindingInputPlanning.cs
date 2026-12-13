using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;

namespace Inno.Build.Bindings;

internal sealed class BindingInputPlanning
{
    private readonly BindingDefinitionReader m_bindingDefinitionReader = new();
    private readonly NativeBindingGenerationIdentity m_nativeBindingGenerationIdentity = new();
    private readonly NativeBuildFingerprint m_nativeBuildFingerprint = new();

    internal ValueTask<string> ComputeAsync(
        NativeBuildContext context,
        NativeBindingGenerationRequest request,
        NativeBindingProfile profile,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        List<string> declarations = ["binding-source-inputs", request.targetID, request.outputMode.ToString()];
        foreach (NativeComponentDescriptor component in request.components)
        {
            BindingGenerationConfiguration definition = m_bindingDefinitionReader.Read(context, component, request, profile);
            declarations.Add(
                m_nativeBindingGenerationIdentity.Compute(
                    definition.Load(context, cancellationToken),
                    definition,
                    context,
                    cancellationToken
                )
            );
        }
        return ValueTask.FromResult(m_nativeBuildFingerprint.Create(context, declarations, [], cancellationToken));
    }
}
