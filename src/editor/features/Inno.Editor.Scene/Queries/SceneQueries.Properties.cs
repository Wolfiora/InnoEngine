using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scripting.Api;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneQueries
{
    private readonly ScenePropertySerialization m_scenePropertySerialization = new();

    /// <summary>
    /// Gets the current revision for presentation invalidation, or null when no Play world is presented.
    /// </summary>
    [ScriptingApiIgnore]
    public ulong? playPropertyVersion
    {
        get
        {
            EnsureActive();
            return m_workspace.playHierarchy?.inspectionVersion;
        }
    }

    /// <summary>
    /// Reads a property page independently of panel visibility. Call on the Editor owner thread.
    /// Computed conditions await the current authoring generation. A temporary Play observation is released
    /// on completion, retirement, cancellation or timeout.
    /// </summary>
    /// <param name="reference">
    /// Exact property owner in the current world.
    /// </param>
    /// <param name="offset">
    /// Number of readable properties to skip.
    /// </param>
    /// <param name="count">
    /// Maximum number of rows, from one to one thousand.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels this read without disturbing other observers.
    /// </param>
    /// <returns>
    /// An owned page. Unavailable targets fail the read instead of returning an empty page.
    /// </returns>
    [ScriptingApiIgnore]
    public Task<IReadOnlyList<ScenePropertySnapshot>> ReadPropertiesAsync(
        EditorObjectReference reference,
        int offset = 0,
        int count = 100,
        CancellationToken cancellationToken = default
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureActive();
        if (PlayProjectionFor(reference) is not { } projection)
        {
            IReadOnlyList<ScenePropertySnapshot> page = GetProperties(reference, offset, count);
            return m_pendingConditions.TryGetValue(reference, out ConditionRead? pending)
                   ? pending.ReadAsync(offset, count, cancellationToken)
                   : Task.FromResult(page);
        }
        using IDisposable operation = EnterQuery(offset, count);
        return projection.ReadPropertiesAsync(reference, offset, count, cancellationToken);
    }

    /// <summary>
    /// Creates a consumer of Edit condition changes and detached Play property samples.
    /// </summary>
    /// <returns>
    /// An interest to update while displaying targets and dispose when the consumer closes.
    /// </returns>
    /// <remarks>
    /// Use on the Editor owner thread. Changing the interest never waits for the worker.
    /// </remarks>
    [ScriptingApiIgnore]
    public ScenePropertyObservation ObserveProperties()
    {
        EnsureActive();
        return new(this, ObservePropertyProjection);
    }

    /// <summary>
    /// Gets the sampling state of an exact Play target, without requesting a read.
    /// </summary>
    /// <param name="reference">
    /// An exact reference from the Play hierarchy projection.
    /// </param>
    /// <returns>
    /// The state of the last local inspection publication.
    /// </returns>
    public ScenePropertyProjectionState GetPropertyProjectionState(EditorObjectReference reference)
    {
        EnsureActive();
        if (PlayProjectionFor(reference) is { } projection)
        {
            return projection.GetInspectionState(reference);
        }
        return FindHierarchyTarget(reference) is null
               ? ScenePropertyProjectionState.Retired
               : ScenePropertyProjectionState.NotApplicable;
    }

    /// <summary>
    /// Captures readable serialized property contracts and values without changing the target or its History.
    /// </summary>
    /// <param name="reference">
    /// Exact current scene, object, component or system identity.
    /// </param>
    /// <param name="offset">
    /// Non-negative number of readable properties to skip.
    /// </param>
    /// <param name="count">
    /// Maximum page size, from one through one thousand.
    /// </param>
    /// <returns>
    /// Owned property descriptions. Use the first contract's name and json in a ScenePropertyAssignment.
    /// Capture failures are reported per property, while stale targets and retirement barriers reject the query.
    /// </returns>
    /// <remarks>
    /// Hidden fields remain discoverable. Visibility controls default presentation only. Check
    /// <see cref="ScenePropertySnapshot.canWrite"/> for permission. Unresolved conditions leave the field
    /// visible with a diagnostic in its tooltip. Use ReadPropertiesAsync to await computed conditions.
    /// For Play targets this only reads the last published property page. It returns an empty page until a sample arrives.
    /// A scene reference token contains its exact runtime address and persistent identity; asset tokens contain
    /// persistent asset and stable type identities. Assignment resolves them in the current property owner.
    /// </remarks>
    public IReadOnlyList<ScenePropertySnapshot> GetProperties(
        EditorObjectReference reference,
        int offset = 0,
        int count = 100
    ) {
        using IDisposable operation = EnterQuery(offset, count);
        if (PlayProjectionFor(reference) is { } projection)
        {
            return projection.GetProperties(reference, offset, count);
        }
        EngineObject target = Resolve<EngineObject>(reference);
        if (target is not ISerializable serializable)
        {
            return [];
        }
        GameScene scene = OwnerScene(target);
        using IDisposable world = FindLocalSession(scene)?.EnterExecutionScope() ?? m_workspace.EnterSceneExecutionScope();
        var references = new ScenePropertyReferences(scene, m_workspace, m_interactions);
        if (target is MissingGameBehavior component
            && FindDeclaration(component.missingType, SceneObjectKind.Component) is { } behavior
        ) {
            return CaptureDetached(component, behavior, component.CaptureSerializedState(), references, offset, count);
        }
        if (target is MissingGameSystem system && FindDeclaration(system.missingType, SceneObjectKind.System) is { } declaration)
        {
            return CaptureDetached(system, declaration, system.CaptureSerializedState(), references, offset, count);
        }
        return Array.AsReadOnly(
            m_workspace.serialization.GetProperties(serializable)
                .Where(static property => property.canRead && property.visibility != PropertyVisibility.RuntimeGet)
                .Select(property => (property, inspection: DescribeInspection(target, scene, property)))
                .Skip(offset)
                .Take(count)
                .Select(item => CaptureProperty(reference, item.property, item.inspection, references))
                .ToArray()
        );
    }

    /// <summary>
    /// Determines whether a scene member belongs in the Inspector's serialized property rows.
    /// </summary>
    /// <param name="kind">
    /// The scene role of the inspected target.
    /// </param>
    /// <param name="hasActivationControl">
    /// Whether the target exposes activation through its header.
    /// </param>
    /// <param name="inspection">
    /// The member's evaluated inspection metadata.
    /// </param>
    /// <returns>
    /// Whether the property is visible in the serialized rows.
    /// </returns>
    [ScriptingApiIgnore]
    public static bool IsInspectorPropertyRowVisible(
        SceneObjectKind kind,
        bool hasActivationControl,
        InspectionPropertyState inspection
    ) {
        string name = inspection.name;
        return inspection.isVisible
               && !(kind is SceneObjectKind.Scene or SceneObjectKind.Object && name.Equals("name", StringComparison.OrdinalIgnoreCase))
               && !(hasActivationControl && name is "activeSelf" or "enabled")
               && !(kind == SceneObjectKind.Object && name is "tag" or "layer");
    }

    internal bool InspectionChanged(
        EditorObjectReference target,
        ulong previous
    ) => m_workspace.playHierarchy?.InspectionChanged(target, previous) == true;

    internal Type ResolveDetachedProperty(
        EngineObject target,
        string property,
        out InspectionPropertyState inspection
    ) {
        AuthoringType? declaration = target switch
        {
            MissingGameBehavior component => FindDeclaration(component.missingType, SceneObjectKind.Component),
            MissingGameSystem system => FindDeclaration(system.missingType, SceneObjectKind.System),
            _ => null
        };
        if (declaration is null || !declaration.properties.TryGetValue(property, out string? contract)
            || DetachedType(contract) is not { } type
        ) {
            throw new ArgumentException("The current declaration has no such supported property.", nameof(property));
        }
        AuthoringField field = declaration.fields[property];
        if (field.readOnly || !m_workspace.CanEdit(OwnerScene(target)))
        {
            throw new InvalidOperationException($"Property '{property}' is read-only.");
        }
        inspection = new InspectionPropertyState(
            property,
            field.label,
            field.tooltip,
            field.visible,
            field.readOnly,
            field.minimum,
            field.maximum,
            []
        );
        return type;
    }

    internal Dictionary<string, Type> GetDetachedTypes(AuthoringType declaration)
    {
        var types = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach ((string name, string contract) in declaration.properties)
        {
            Type? type = DetachedType(contract);
            if (type is not null)
            {
                types.Add(name, type);
            }
        }
        return types;
    }

    internal bool RequiresAuthoring(
        AuthoringType declaration,
        string name
    ) => declaration.fields.TryGetValue(name, out AuthoringField? field)
         && (field.usesConverter || DetachedType(declaration.properties[name]) is null);

    private IDisposable? ObservePropertyProjection(EditorObjectReference reference)
    {
        EnsureActive();
        return PlayProjectionFor(reference)?.ObserveInspection(reference);
    }

    private IReadOnlyList<ScenePropertySnapshot> CaptureDetached(
        EngineObject target,
        AuthoringType declaration,
        byte[] state,
        ScenePropertyReferences references,
        int offset,
        int count
    ) {
        IReadOnlyDictionary<string, object?> values = ReadDetachedValues(target, declaration, state);
        SerializationRegistry serialization = m_workspace.serialization;
        ConditionResult? conditions = null;
        bool readOnly = !m_workspace.CanEdit(OwnerScene(target));
        List<ScenePropertySnapshot> properties = [];
        Dictionary<string, string?> requests = declaration.fields.Where(pair => RequiresAuthoring(declaration, pair.Key))
            .ToDictionary(pair => pair.Key, _ => (string?)null, StringComparer.Ordinal);
        foreach (string name in declaration.properties.Keys.Where(IsSupported).Skip(offset).Take(count))
        {
            if (requests.ContainsKey(name))
            {
                ConditionResult result = Computed();
                ScriptExecutionProperty? row = result.projected?.FirstOrDefault(item => item.name == name);
                InspectionPropertyState stateInfo = DescribeDetached(
                    declaration.fields[name],
                    name,
                    readOnly || row is null || row.readOnlyReason.Length != 0,
                    values,
                    Computed
                );
                string reason = row?.unavailableReason ?? result.error ?? "The script property is unavailable.";
                properties.Add(new ScenePropertySnapshot(
                    EditorObjectReference.Capture(target),
                    stateInfo,
                    row is null ? [] : ScenePropertySnapshot.ReadContracts(row),
                    row?.json,
                    reason,
                    readOnlyReason: row?.readOnlyReason ?? reason
                ) { requiresAuthoring = true, headers = declaration.fields[name].headers });
                continue;
            }
            object? value = values[name];
            Type type = DetachedType(declaration.properties[name])!;
            EditorValueInspection captured = m_editorValueCodec.InspectValue(value, type, serialization, references);
            InspectionPropertyState inspection = DescribeDetached(declaration.fields[name], name, readOnly, values, Computed);
            var property = new ScenePropertySnapshot(
                EditorObjectReference.Capture(target),
                inspection,
                captured.convertedContracts ?? m_editorValueCodec.Describe(type, serialization),
                captured.json,
                string.Empty,
                captured,
                inspection.isReadOnly ? $"Property '{name}' is read-only." : string.Empty
            )
            {
                headers = declaration.fields[name].headers,
                isAssetReference = typeof(AssetObject).IsAssignableFrom(type)
            };
            properties.Add(property);
        }
        return properties;

        ConditionResult Computed()
            => conditions ??= ReadConditions(target, declaration.id, state, values, requests.Count == 0 ? null : requests);

        bool IsSupported(string name)
            => requests.ContainsKey(name)
               || values.ContainsKey(name) && DetachedType(declaration.properties[name]) is not null;
    }

    private IReadOnlyDictionary<string, object?> ReadDetachedValues(
        EngineObject target,
        AuthoringType declaration,
        byte[] state
    ) {
        Dictionary<string, Type> types = GetDetachedTypes(declaration);
        foreach (AuthoringField field in declaration.fields.Values)
        {
            foreach (AuthoringCondition condition in field.conditions)
            {
                if (condition.numericEnum && declaration.properties.ContainsKey(condition.member))
                {
                    // Core serialization stores enum operands as signed scalars. Never expose them as editable integers.
                    types.TryAdd(condition.member, typeof(long));
                }
            }
        }
        SerializationRegistry serialization = m_workspace.serialization;
        IAssetReferenceResolver assets = m_workspace.pipeline.ForScope(AssetDeploymentScope.Runtime);
        var values = new Dictionary<string, object?>(
            m_scenePropertySerialization.ReadDetachedProperties(target, declaration.defaults, types, serialization, assets)
        );
        IReadOnlyDictionary<string, object?> current = m_scenePropertySerialization.ReadDetachedProperties(
            target,
            state,
            types,
            serialization,
            assets
        );
        foreach ((string name, object? value) in current)
        {
            values[name] = value;
        }
        return values;
    }

    private Type? DetachedType(string contract)
        => contract switch
    {
        "Inno.Scene.GameObject" => typeof(GameObject),
        "Inno.Core.Mathematics.Vector2" => typeof(Inno.Core.Mathematics.Vector2),
        "Inno.Core.Mathematics.Vector3" => typeof(Inno.Core.Mathematics.Vector3),
        "Inno.Core.Mathematics.Vector4" => typeof(Inno.Core.Mathematics.Vector4),
        "Inno.Core.Mathematics.Quaternion" => typeof(Inno.Core.Mathematics.Quaternion),
        "System.Boolean" => typeof(bool),
        "System.Byte" => typeof(byte),
        "System.SByte" => typeof(sbyte),
        "System.Int16" => typeof(short),
        "System.UInt16" => typeof(ushort),
        "System.Int32" => typeof(int),
        "System.UInt32" => typeof(uint),
        "System.Int64" => typeof(long),
        "System.UInt64" => typeof(ulong),
        "System.Single" => typeof(float),
        "System.Double" => typeof(double),
        "System.Decimal" => typeof(decimal),
        "System.Char" => typeof(char),
        "System.String" => typeof(string),
        _ => ResolveAssetType(contract)
    };

    private Type? ResolveAssetType(string contract)
    {
        if (!Guid.TryParseExact(contract, "D", out Guid id) || id == Guid.Empty)
        {
            return null;
        }
        var reference = new TypeRef(id);
        if (!reference.IsValid(m_workspace.types))
        {
            return null;
        }
        Type type = reference.Resolve(m_workspace.types);
        return typeof(AssetObject).IsAssignableFrom(type) ? type : null;
    }

    private InspectionPropertyState DescribeInspection(
        EngineObject target,
        GameScene scene,
        SerializedProperty property
    ) {
        PropertyVisibility required = PropertyVisibility.Serialize | PropertyVisibility.Deserialize;
        return m_inspectionMetadata.Describe(
            target,
            property.name,
            !m_workspace.CanEdit(scene) || !property.canWrite || (property.visibility & required) != required
        );
    }

    private ScenePropertySnapshot CaptureProperty(
        EditorObjectReference target,
        SerializedProperty property,
        InspectionPropertyState inspection,
        ScenePropertyReferences references
    ) {
        IReadOnlyList<EditorActionValueContract> contracts = m_editorValueCodec.Describe(property.propertyType, m_workspace.serialization);
        try
        {
            EditorValueInspection captured = m_editorValueCodec.InspectValue(
                property.GetValue(),
                property.propertyType,
                m_workspace.serialization,
                references
            );
            return new ScenePropertySnapshot(
                target,
                inspection,
                captured.convertedContracts ?? contracts,
                captured.json,
                string.Empty,
                captured
            );
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            return new ScenePropertySnapshot(target, inspection, contracts, null, exception.Message);
        }
    }
}
