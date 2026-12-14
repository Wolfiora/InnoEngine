using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.References;

namespace Inno.Scene;

internal sealed class SceneReloadStateTransfer : IReferenceRecoveryParticipant
{
    private readonly SceneLifecycle m_sceneLifecycle = new();
    private readonly ComponentFactory m_componentFactory = new();
    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly IAssetReferenceResolver m_assets;
    private readonly TypeCacheReloadContext m_context;
    private readonly SerializationRegistry m_serialization;
    private readonly List<SceneState> m_scenes;
    private readonly List<Replacement> m_replacements = [];
    private readonly List<SceneReloadDiagnostic> m_diagnostics = [];
    private bool m_applied;
    private bool m_finished;

    private SceneReloadStateTransfer(
        TypeCacheReloadContext context,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets,
        List<SceneState> scenes
    ) {
        m_context = context;
        m_serialization = serialization;
        m_assets = assets;
        m_scenes = scenes;
    }

    void IGenerationChange.PrepareForActivation() => PrepareForActivation();

    void IGenerationChange.Apply() => Apply();

    void IGenerationChange.RollbackStructure() => RollbackStructure();

    void IGenerationChange.RestorePreviousState() => RestorePreviousState();

    void IGenerationChange.Complete() => Complete();

    void IReferenceRecoveryParticipant.Validate(IReadOnlyList<ReferenceRecoveryChange> changes)
    {
        foreach (ReferenceRecoveryChange change in changes)
        {
            ReferenceResolution resolution = change.resolution;
            if (resolution.state is ReferenceResolutionState.Invalid or ReferenceResolutionState.TypeMismatch)
            {
                throw new InvalidOperationException($"Recovery slot '{change.missingState.key}': {resolution.diagnostic}");
            }
        }
    }

    internal IReadOnlyList<object> retiredObjects
        => m_scenes
            .SelectMany(static scene => scene.states)
            .Where(state => m_context.IsRetired(state.activeType))
            .Select(static state => (object)state.target)
            .ToArray();

    internal IReadOnlyList<SceneReloadDiagnostic> diagnostics => m_diagnostics;

    internal void PrepareForActivation()
    {
        EnsureActive();
        foreach (ObjectState state in RetiredStates())
        {
            if (state.target is ISceneLifecycleObject lifecycle)
            {
                m_sceneLifecycle.DisableForReload(lifecycle);
            }
        }
    }

    internal void Apply()
    {
        EnsureActive();
        if (m_applied)
        {
            return;
        }
        foreach (SceneState sceneState in m_scenes)
        {
            foreach (ObjectState state in sceneState.states)
            {
                Type? replacementType = ResolveCandidateType(state, m_context);
                bool retired = m_context.IsRetired(state.activeType);
                bool recovering = state.target is MissingGameComponent or MissingGameSystem
                                  && replacementType is not null;
                if (!retired && !recovering)
                {
                    continue;
                }

                Type effectiveType = replacementType ?? (state.target is GameSystem
                                                         ? typeof(MissingGameSystem)
                                                         : typeof(MissingGameComponent));
                TypeRef replacementTypeRef = m_context.candidate.GetTypeRef(effectiveType);
                EngineObject replacement = CreateReplacement(state, effectiveType);
                if (replacement is not MissingGameComponent and not MissingGameSystem)
                {
                    CopyLifecycle(state.target, replacement);
                }
                if (state.target is GameComponent previousComponent)
                {
                    sceneState.scene.ReplaceComponentForReload(
                        previousComponent,
                        (GameComponent)replacement,
                        replacementTypeRef.runtimeID
                    );
                }
                else
                {
                    sceneState.scene.ReplaceSystemForReload(
                        (GameSystem)state.target,
                        (GameSystem)replacement,
                        replacementTypeRef.runtimeID
                    );
                }
                state.currentTarget = replacement;
                m_replacements.Add(new Replacement(sceneState.scene, state.target, replacement, state.activeType));
            }
            RestoreState(sceneState, useCurrentTargets: true);
        }
        m_applied = true;
    }

    internal void RollbackStructure()
    {
        if (m_finished)
        {
            return;
        }
        for (int i = m_replacements.Count - 1; i >= 0; i--)
        {
            Replacement replacement = m_replacements[i];
            if (replacement.previous is GameComponent previousComponent)
            {
                replacement.scene.ReplaceComponentForReload(
                    (GameComponent)replacement.current,
                    previousComponent,
                    replacement.previousType.runtimeID
                );
            }
            else
            {
                replacement.scene.ReplaceSystemForReload(
                    (GameSystem)replacement.current,
                    (GameSystem)replacement.previous,
                    replacement.previousType.runtimeID
                );
            }
        }
        foreach (SceneState sceneState in m_scenes)
        {
            foreach (ObjectState state in sceneState.states)
            {
                state.currentTarget = state.target;
            }
        }
        m_replacements.Clear();
        m_applied = false;
    }

    internal void RestorePreviousState()
    {
        EnsureActive();
        List<Exception>? failures = null;
        foreach (SceneState sceneState in m_scenes)
        {
            try
            {
                RestoreState(sceneState, useCurrentTargets: false);
            }
            catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                failures ??= [];
                failures.Add(exception);
            }
            RestorePreviousLifecycleState(sceneState, ref failures);
        }
        if (failures is not null)
        {
            throw new AggregateException("Previous scene state restoration was incomplete.", failures);
        }
    }

    internal void Complete()
    {
        EnsureActive();
        List<Exception> failures = [];
        foreach (Replacement replacement in m_replacements)
        {
            try
            {
                if (replacement.previous is GameComponent component && !component.isDestroyed)
                {
                    component.Detach();
                }
                else if (replacement.previous is GameSystem system && !system.isDestroyed)
                {
                    system.Detach();
                }
            }
            catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                failures.Add(exception);
                m_diagnostics.Add(
                    new SceneReloadDiagnostic(
                        "INNOHR0004",
                        DiagnosticSeverity.Error,
                        $"Retired scene element '{replacement.previous.GetType().FullName}' failed during cleanup: {exception.Message}",
                        replacement.scene.identity.persistentID,
                        replacement.previous.identity.persistentID,
                        string.Empty,
                        replacement.previous.GetType().FullName ?? replacement.previous.GetType().Name,
                        string.Empty
                    )
                );
            }
        }
        m_replacements.Clear();
        m_scenes.Clear();
        m_finished = true;
        if (failures.Count > 0)
        {
            throw new AggregateException("Retired scene elements failed cleanup after all elements were attempted.", failures);
        }
    }

    internal IEnumerable<SerializedMissingState> CaptureRecoveryStates()
    {
        foreach (SceneState sceneState in m_scenes)
        {
            foreach (ObjectState state in sceneState.states)
            {
                Guid elementID = state.target.identity.persistentID;
                yield return new SerializedMissingState(
                    new ReferenceKey(elementID, "element"),
                    new ReferenceDescriptor(
                        SceneElementReferenceResolver.id,
                        elementID,
                        state.logicalType.stableID,
                        state.typeName
                    ),
                    state.data
                );
                foreach (AssetDependency dependency in state.dependencies.Distinct())
                {
                    yield return new SerializedMissingState(
                        new ReferenceKey(elementID, $"assets/{dependency.persistentID:D}"),
                        new ReferenceDescriptor(
                            new ReferenceKindID(IAssetReferenceResolver.KIND_ID),
                            dependency.persistentID,
                            dependency.type.stableID,
                            lastKnownPath: dependency.lastKnownPath
                        ),
                        []
                    );
                }
            }
        }
    }

    internal static SceneReloadStateTransfer Capture(
        SceneWorld world,
        TypeCacheReloadContext context,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(assets);
        List<SceneState> scenes = [];
        foreach (GameScene scene in world.loadedScenes)
        {
            SceneStructureSnapshot structure = scene.CaptureStructure();
            EngineObject[] engineObjects = structure.objects
                .SelectMany(static entry => entry.components.Cast<EngineObject>().Prepend(entry.gameObject))
                .Concat(scene.GetSystems())
                .ToArray();
            var sourceIDs = new Dictionary<EngineObject, Guid>(ReferenceEqualityComparer.Instance);
            foreach (EngineObject target in engineObjects)
            {
                sourceIDs.Add(target, target.identity.persistentID);
            }
            var references = new SceneGraphReferenceMap(scene, sourceIDs);
            List<ObjectState> states = [];
            using (references.Enter())
            {
                foreach (GameComponent component in structure.objects.SelectMany(static entry => entry.components))
                {
                    states.Add(CaptureState(component, context.previous, serialization, assets));
                }
                foreach (GameSystem system in scene.GetSystems())
                {
                    states.Add(CaptureState(system, context.previous, serialization, assets));
                }
            }

            ValidateMultiplicity(scene, structure, context);
            scenes.Add(new SceneState(scene, engineObjects, sourceIDs, states));
        }
        return new SceneReloadStateTransfer(context, serialization, assets, scenes);
    }

    private EngineObject CreateReplacement(
        ObjectState state,
        Type replacementType
    ) {
        if (replacementType == typeof(MissingGameComponent))
        {
            return new MissingGameComponent(state.logicalType, state.typeName, state.data, state.dependencies);
        }
        if (replacementType == typeof(MissingGameSystem))
        {
            return new MissingGameSystem(state.logicalType, state.typeName, state.data, state.dependencies);
        }
        try
        {
            return state.target is GameComponent
                   ? m_componentFactory.Create(replacementType, m_context.candidate)
                   : (EngineObject)m_context.candidate.CreateInstance(replacementType);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"Hot-reload replacement '{replacementType.FullName}' requires a parameterless constructor.",
                exception
            );
        }
    }

    private void RestoreState(
        SceneState sceneState,
        bool useCurrentTargets
    ) {
        EngineObject[] currentObjects = sceneState.engineObjects
            .Select(engineObject => (
                sceneState.states.FirstOrDefault(state => ReferenceEquals(state.target, engineObject))
                    is ObjectState state
                ? useCurrentTargets ? state.currentTarget : state.target
                : engineObject
            ))
            .ToArray();
        var references = new SceneGraphReferenceMap(sceneState.scene);
        var currentByPersistentID = new Dictionary<Guid, EngineObject>();
        for (int i = 0; i < currentObjects.Length; i++)
        {
            references.Register(sceneState.engineObjects[i].identity.persistentID, currentObjects[i]);
            currentByPersistentID[currentObjects[i].identity.persistentID] = currentObjects[i];
        }
        foreach (ObjectState state in sceneState.states)
        {
            IReadOnlyDictionary<Guid, Guid>? aliases = state.target switch
            {
                MissingGameComponent component => component.referenceAliases,
                MissingGameSystem system => system.referenceAliases,
                _ => null
            };
            if (aliases is null)
            {
                continue;
            }
            foreach ((Guid alias, Guid targetPersistentID) in aliases)
            {
                if (!currentByPersistentID.TryGetValue(targetPersistentID, out EngineObject? target))
                {
                    throw new InvalidOperationException(
                        $"Missing scene state reference alias '{alias}' targets unavailable identity '{targetPersistentID}'."
                    );
                }
                references.Register(alias, target);
            }
        }
        List<Exception>? restoreFailures = null;
        using (references.Enter())
        {
            foreach (ObjectState state in sceneState.states)
            {
                ISerializable target = (ISerializable)(useCurrentTargets ? state.currentTarget : state.target);
                if (target is MissingGameComponent or MissingGameSystem)
                {
                    continue;
                }
                SerializationPropertyRestoreResult result;
                try
                {
                    result = m_serialization.RestorePropertiesData(
                        target,
                        state.data,
                        useCurrentTargets && state.target is not MissingGameComponent and not MissingGameSystem
                        ? SerializationPropertyRestoreMode.CollectFailures
                        : SerializationPropertyRestoreMode.Strict,
                        m_assetSerializationContext.Create(m_assets)
                    );
                }
                catch (Exception exception) when (!useCurrentTargets && exception is not RetirementPendingException)
                {
                    restoreFailures ??= [];
                    restoreFailures.Add(
                        new InvalidOperationException(
                            $"Previous state restoration failed for '{target.GetType().FullName}'.",
                            exception
                        )
                    );
                    continue;
                }
                if (!useCurrentTargets)
                {
                    continue;
                }
                if (state.target is MissingGameComponent or MissingGameSystem
                    && (!result.success || result.ignoredCount != 0)
                ) {
                    throw new InvalidOperationException(
                        $"Missing scene element '{state.target.identity.persistentID}' could not restore its complete preserved state."
                    );
                }
                for (int i = 0; i < result.failures.Count; i++)
                {
                    SerializationPropertyRestoreFailure failure = result.failures[i];
                    string previousType = GetTypeDisplayName(failure.previousPropertyType);
                    string currentType = GetTypeDisplayName(failure.currentPropertyType);
                    m_diagnostics.Add(
                        new SceneReloadDiagnostic(
                            "INNOHR0001",
                            DiagnosticSeverity.Warning,
                            $"Hot reload skipped '{target.GetType().FullName}.{failure.name}' because "
                            + $"serialized type '{previousType}' is incompatible with '{currentType}'. "
                            + $"The new member default value was preserved. {failure.message}",
                            sceneState.scene.identity.persistentID,
                            ((EngineObject)target).identity.persistentID,
                            failure.name,
                            previousType,
                            currentType
                        )
                    );
                }
            }
        }
        if (restoreFailures is not null)
        {
            throw new AggregateException("One or more previous scene objects could not be restored.", restoreFailures);
        }
    }

    private IEnumerable<ObjectState> RetiredStates()
        => m_scenes.SelectMany(static scene => scene.states)
            .Where(state => m_context.IsRetired(state.activeType));

    private void EnsureActive()
    {
        if (m_finished)
        {
            throw new InvalidOperationException("Scene hot-reload migration is already finished.");
        }
    }

    private static void RestorePreviousLifecycleState(
        SceneState sceneState,
        ref List<Exception>? failures
    ) {
        foreach (ObjectState state in sceneState.states)
        {
            if (state.target is not ISceneLifecycleObject lifecycle
                || lifecycle.lifecycleWasEnabled == state.lifecycleWasEnabled
            ) {
                continue;
            }

            lifecycle.lifecycleWasEnabled = state.lifecycleWasEnabled;
            try
            {
                if (state.lifecycleWasEnabled)
                {
                    lifecycle.DispatchEnable();
                }
                else
                {
                    lifecycle.DispatchDisable();
                }
            }
            catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                failures ??= [];
                failures.Add(
                    new InvalidOperationException(
                        $"Lifecycle compensation failed for '{state.target.GetType().FullName}'.",
                        exception
                    )
                );
            }
        }
    }

    private static void CopyLifecycle(
        EngineObject previous,
        EngineObject replacement
    ) {
        if (previous is GameBehavior previousBehavior && replacement is GameBehavior replacementBehavior)
        {
            replacementBehavior.enabled = previousBehavior.enabled;
            replacementBehavior.lifecycleWasEnabled = false;
            replacementBehavior.lifecycleAwakeCalled = previousBehavior.lifecycleAwakeCalled;
            replacementBehavior.lifecycleStartCalled = previousBehavior.lifecycleStartCalled;
            return;
        }
        if (previous is GameSystem previousSystem && replacement is GameSystem replacementSystem)
        {
            replacementSystem.enabled = previousSystem.enabled;
            replacementSystem.lifecycleAwakeCalled = previousSystem.lifecycleAwakeCalled;
            replacementSystem.lifecycleStartCalled = previousSystem.lifecycleStartCalled;
            replacementSystem.lifecycleWasEnabled = false;
        }
    }

    private static string GetTypeDisplayName(Type type) => type.FullName ?? type.Name;

    private static Type? ResolveCandidateType(
        ObjectState state,
        TypeCacheReloadContext context
    ) {
        Type requiredBase = state.target is GameSystem ? typeof(GameSystem) : typeof(GameComponent);
        Type? candidate = null;
        if (state.target is MissingGameComponent or MissingGameSystem)
        {
            _ = TryResolve(state.logicalType, context.candidate, out candidate);
        }
        else if (context.IsRetired(state.activeType)
                 && context.TryResolveReplacement(state.activeType, out TypeRef replacement)
        ) {
            candidate = replacement.Resolve(context.candidate);
        }
        if (candidate is null)
        {
            return null;
        }
        if (!requiredBase.IsAssignableFrom(candidate) || candidate.IsAbstract
            || candidate == typeof(MissingGameComponent) || candidate == typeof(MissingGameSystem)
        ) {
            throw new InvalidOperationException(
                $"Stable type id '{state.logicalType.stableID:D}' resolves to invalid replacement '{candidate.FullName}'."
            );
        }
        return candidate;
    }

    private static ObjectState CaptureState(
        EngineObject target,
        TypeCacheSnapshot types,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        TypeRef activeType = types.GetTypeRef(target.GetType());
        if (target is MissingGameComponent missingComponent)
        {
            return new ObjectState(
                target,
                activeType,
                missingComponent.missingType,
                missingComponent.missingTypeName,
                missingComponent.CaptureSerializedState(),
                missingComponent.dependencies.ToArray()
            );
        }
        if (target is MissingGameSystem missingSystem)
        {
            return new ObjectState(
                target,
                activeType,
                missingSystem.missingType,
                missingSystem.missingTypeName,
                missingSystem.CaptureSerializedState(),
                missingSystem.dependencies.ToArray()
            );
        }
        var dependencies = new AssetDependencyCollection();
        byte[] data = serialization.CapturePropertiesData(
            (ISerializable)target,
            new AssetSerializationContext().Create(assets, dependencies)
        );
        return new ObjectState(
            target,
            activeType,
            activeType,
            target.GetType().FullName ?? target.GetType().Name,
            data,
            dependencies.dependencies.ToArray()
        );
    }

    private static void ValidateMultiplicity(
        GameScene scene,
        SceneStructureSnapshot structure,
        TypeCacheReloadContext context
    ) {
        foreach (SceneObjectStructureSnapshot entry in structure.objects)
        {
            var groups = new Dictionary<TypeRef, MultiplicityGroup>();
            foreach (GameComponent component in entry.components)
            {
                ActiveTypeInfo type = ResolveActiveType(component, context);
                if (!groups.TryGetValue(type.typeRef, out MultiplicityGroup? group))
                {
                    groups.Add(type.typeRef, new MultiplicityGroup(type.displayName, type.allowsMultiple));
                }
                else
                {
                    group.count++;
                }
            }
            foreach (MultiplicityGroup group in groups.Values)
            {
                if (group.count <= 1 || group.allowsMultiple)
                {
                    continue;
                }
                throw new InvalidOperationException(
                    $"Script reload would leave GameObject '{entry.gameObject.name}' "
                    + $"({entry.gameObject.identity.persistentID}) with {group.count} instances of unique component "
                    + $"'{group.displayName}'. Remove duplicate components or restore "
                    + $"[{nameof(AllowMultipleComponentAttribute)}] before reloading."
                );
            }
        }

        var systemGroups = new Dictionary<TypeRef, MultiplicityGroup>();
        foreach (GameSystem system in scene.GetSystems())
        {
            ActiveTypeInfo type = ResolveActiveType(system, context);
            if (!systemGroups.TryGetValue(type.typeRef, out MultiplicityGroup? group))
            {
                systemGroups.Add(type.typeRef, new MultiplicityGroup(type.displayName, type.allowsMultiple));
            }
            else
            {
                group.count++;
            }
        }
        foreach (MultiplicityGroup group in systemGroups.Values)
        {
            if (group.count <= 1 || group.allowsMultiple)
            {
                continue;
            }
            throw new InvalidOperationException(
                $"Script reload would leave scene '{scene.name}' ({scene.identity.persistentID}) with "
                + $"{group.count} instances of unique system '{group.displayName}'. Remove duplicate systems or restore "
                + $"[{nameof(AllowMultipleSystemAttribute)}] before reloading."
            );
        }
    }

    private static ActiveTypeInfo ResolveActiveType(
        EngineObject target,
        TypeCacheReloadContext context
    ) {
        bool isSystem = target is GameSystem;
        Type type = target.GetType();
        Type activeType = type;
        if (target is MissingGameComponent missingComponent)
        {
            activeType = TryResolve(missingComponent.missingType, context.candidate, out Type? recovered)
                         ? recovered!
                         : typeof(MissingGameComponent);
        }
        else if (target is MissingGameSystem missingSystem)
        {
            activeType = TryResolve(missingSystem.missingType, context.candidate, out Type? recovered)
                         ? recovered!
                         : typeof(MissingGameSystem);
        }
        else
        {
            TypeRef previousType = context.previous.GetTypeRef(type);
            if (context.IsRetired(previousType))
            {
                activeType = context.TryResolveReplacement(previousType, out TypeRef replacement)
                             ? replacement.Resolve(context.candidate)
                             : isSystem ? typeof(MissingGameSystem) : typeof(MissingGameComponent);
            }
        }
        TypeRef activeTypeRef = context.candidate.GetTypeRef(activeType);
        bool allowsMultiple = activeType.IsDefined(
            isSystem ? typeof(AllowMultipleSystemAttribute) : typeof(AllowMultipleComponentAttribute),
            inherit: !isSystem
        );
        return new ActiveTypeInfo(activeTypeRef, activeType.FullName ?? activeType.Name, allowsMultiple);
    }

    private static bool TryResolve(
        TypeRef typeRef,
        TypeCacheSnapshot snapshot,
        out Type? type
    ) {
        try
        {
            type = typeRef.Resolve(snapshot);
            return true;
        }
        catch (InvalidOperationException)
        {
            type = null;
            return false;
        }
    }

    private sealed record SceneState(
        GameScene scene,
        EngineObject[] engineObjects,
        IReadOnlyDictionary<EngineObject, Guid> sourceIDs,
        List<ObjectState> states
    );

    private sealed class ObjectState(
        EngineObject target,
        TypeRef activeType,
        TypeRef logicalType,
        string typeName,
        byte[] data,
        AssetDependency[] dependencies
    ) {
        internal EngineObject target { get; } = target;
        internal TypeRef activeType { get; } = activeType;
        internal TypeRef logicalType { get; } = logicalType;
        internal string typeName { get; } = typeName;
        internal byte[] data { get; } = data;
        internal AssetDependency[] dependencies { get; } = dependencies;

        internal bool lifecycleWasEnabled { get; } = target is ISceneLifecycleObject lifecycle && lifecycle.lifecycleWasEnabled;

        internal EngineObject currentTarget { get; set; } = target;
    }

    private sealed record Replacement(
        GameScene scene,
        EngineObject previous,
        EngineObject current,
        TypeRef previousType
    );

    private sealed class MultiplicityGroup(
        string displayName,
        bool allowsMultiple
    ) {
        internal string displayName { get; } = displayName;
        internal bool allowsMultiple { get; } = allowsMultiple;
        internal int count { get; set; } = 1;
    }

    private readonly record struct ActiveTypeInfo(
        TypeRef typeRef,
        string displayName,
        bool allowsMultiple
    );
}
