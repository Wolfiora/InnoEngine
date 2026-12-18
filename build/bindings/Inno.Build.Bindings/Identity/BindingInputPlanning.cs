using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;

namespace Inno.Build.Bindings;

internal sealed class BindingInputPlanning
{
    private readonly BindingAnalysisCache m_cache = new();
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
        string sdk = GetToolIdentity(context, request, cancellationToken);
        foreach (NativeComponentDescriptor component in request.components)
        {
            BindingGenerationConfiguration definition = m_bindingDefinitionReader.Read(context, component, request, profile);
            PlannedInput input = Resolve(context, definition, sdk, null, cancellationToken);
            declarations.Add(input.fingerprint);
            plan.Add(component.nativeProject, input);
        }
        string fingerprint = m_nativeBuildFingerprint.Create(context, declarations, [], cancellationToken);
        // Transfer one complete analysis to generation in this exact frozen context, never to another operation.
        m_plans.AddOrUpdate(context, plan);
        return ValueTask.FromResult(fingerprint);
    }

    internal string GetToolIdentity(
        NativeBuildContext context,
        NativeBindingGenerationRequest request,
        CancellationToken cancellationToken
    ) {
        if (request.outputMode != NativeBindingOutputMode.TargetArtifacts || context.toolchain is not { } tools)
        {
            return string.Empty;
        }
        return m_nativeBuildFingerprint.Create(
            context,
            tools.declarations,
            tools.inputPaths.Select(path => NativeBuildInput.FromPath(context.engineRoot, path)),
            cancellationToken
        );
    }

    internal PlannedInput Resolve(
        NativeBuildContext context,
        BindingGenerationConfiguration definition,
        string sdk,
        PlannedInput? planned,
        CancellationToken cancellationToken
    ) {
        BGCS.GenerationRequest loaded = definition.Load(context, cancellationToken);
        if (planned is null && sdk.Length != 0)
        {
            planned = m_cache.Read(context, definition, sdk, cancellationToken);
        }
        if (planned is not null && planned.sdk == sdk && planned.baseDirectory == loaded.baseDirectory
            && Compute(planned.analysis) == planned.fingerprint
        ) {
            return planned;
        }
        BindingAnalysis analysis = m_nativeBindingGenerationIdentity.Analyze(loaded, definition, context, cancellationToken);
        return new PlannedInput(loaded.baseDirectory, analysis, Compute(analysis), sdk) { pending = sdk.Length != 0 };

        string Compute(BindingAnalysis value)
            => m_nativeBindingGenerationIdentity.Compute(loaded, definition, context, value, cancellationToken);
    }

    internal void Publish(
        NativeBuildContext context,
        BindingGenerationConfiguration definition,
        PlannedInput input
    ) {
        if (input.pending)
        {
            m_cache.Publish(context, definition, input);
        }
    }

    internal sealed record PlannedInput(
        string baseDirectory,
        BindingAnalysis analysis,
        string fingerprint,
        string sdk
    ) {
        [JsonIgnore]
        internal bool pending { get; init; }
    }
}
