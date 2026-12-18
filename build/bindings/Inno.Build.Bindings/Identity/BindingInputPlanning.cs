using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;

namespace Inno.Build.Bindings;

internal sealed class BindingInputPlanning
{
    private readonly BindingDefinitionReader m_bindingDefinitionReader = new();
    private readonly NativeBindingGenerationIdentity m_nativeBindingGenerationIdentity = new();
    private readonly NativeBuildFingerprint m_nativeBuildFingerprint = new();
    private readonly ConditionalWeakTable<NativeBuildContext, Dictionary<string, PlannedInput>> m_plans = new();

    internal IReadOnlyDictionary<string, PlannedInput>? TakePlan(NativeBuildContext context)
    {
        lock (m_plans)
        {
            if (!m_plans.TryGetValue(context, out Dictionary<string, PlannedInput>? plan))
            {
                return null;
            }
            m_plans.Remove(context);
            return plan;
        }
    }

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
        var plan = new Dictionary<string, PlannedInput>(StringComparer.Ordinal);
        foreach (NativeComponentDescriptor component in request.components)
        {
            BindingGenerationConfiguration definition = m_bindingDefinitionReader.Read(context, component, request, profile);
            BGCS.GenerationRequest loaded = definition.Load(context, cancellationToken);
            BindingAnalysis analysis = m_nativeBindingGenerationIdentity.Analyze(loaded, definition, context, cancellationToken);
            string identity = m_nativeBindingGenerationIdentity.Compute(
                loaded,
                definition,
                context,
                analysis,
                cancellationToken
            );
            declarations.Add(identity);
            plan.Add(component.nativeProject, new PlannedInput(loaded.baseDirectory, analysis, identity));
        }
        string fingerprint = m_nativeBuildFingerprint.Create(context, declarations, [], cancellationToken);
        // Transfer one complete analysis to generation in this exact frozen context, never to another operation.
        m_plans.AddOrUpdate(context, plan);
        return ValueTask.FromResult(fingerprint);
    }

    internal sealed record PlannedInput(
        string baseDirectory,
        BindingAnalysis analysis,
        string fingerprint
    );
}
