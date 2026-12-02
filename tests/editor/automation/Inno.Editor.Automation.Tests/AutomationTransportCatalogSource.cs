using System;
using System.Collections.Generic;
using System.Reflection;
using Inno.Adapter.Modules.DotNet;
using Inno.Extensibility.Catalogs;
using Inno.Extensibility.Types;

namespace Inno.Editor.Automation.Tests;

internal sealed class AutomationTransportCatalogSource : ITypeCatalogSource
{
    private static readonly IReadOnlyList<Type> PROBES = Array.AsReadOnly(new[]
    {
        typeof(AutomationArtifactAction),
        typeof(AutomationCancelableAction),
        typeof(AutomationClientRetirementModule),
        typeof(AutomationDeferredAction),
        typeof(AutomationDeferredCompletionAction),
        typeof(AutomationHoldClientRetirementAction),
        typeof(AutomationLargeArtifactAction),
        typeof(AutomationMissingArtifactPayloadAction),
        typeof(AutomationPngArtifactAction),
        typeof(AutomationRetainableArtifactAction),
        typeof(AutomationStagingArtifactAction),
        typeof(AutomationTransportProbe),
        typeof(AutomationTransportProbe.CountQuery),
        typeof(AutomationTransportProbe.CreateAction),
        typeof(AutomationTransportProbe.HistoryHandler),
        typeof(AutomationTransportProbe.IncrementAction)
    });

    private readonly ReflectionTypeCatalogSource m_reflection = new();

    /// <inheritdoc/>
    public IReadOnlyList<Type> GetTypes(Assembly assembly)
        => assembly == typeof(AutomationTransportCatalogSource).Assembly ? PROBES : m_reflection.GetTypes(assembly);

    /// <inheritdoc/>
    public TypeCatalogMetadata GetMetadata(Type type) => m_reflection.GetMetadata(type);

    /// <inheritdoc/>
    public Type? ConstructGenericType(
        Type definition,
        IReadOnlyList<Type> arguments
    ) => m_reflection.ConstructGenericType(definition, arguments);

    /// <inheritdoc/>
    public bool CanCreateInstance(Type type) => m_reflection.CanCreateInstance(type);

    /// <inheritdoc/>
    public object CreateInstance(Type type) => m_reflection.CreateInstance(type);
}
