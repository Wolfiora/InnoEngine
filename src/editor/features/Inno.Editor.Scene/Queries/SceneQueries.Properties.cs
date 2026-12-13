using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scripting.Api;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneQueries
{
    private readonly ScenePropertySerialization m_scenePropertySerialization = new();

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
    /// Core serialization metadata selects readable properties. Properties that Inspector conditions currently hide are
    /// included with <see cref="InspectionPropertyState.isVisible"/> false and the members their conditions read, so a
    /// caller can discover them and assign their prerequisites first. Inspection annotations determine editability.
    /// A scene reference token contains its exact runtime address and persistent identity; asset tokens contain
    /// persistent asset and stable type identities. Assignment resolves them in the current property owner.
    /// </remarks>
    public IReadOnlyList<ScenePropertySnapshot> GetProperties(
        EditorObjectReference reference,
        int offset = 0,
        int count = 100
    ) {
        using IDisposable operation = EnterQuery(offset, count);
        using IDisposable execution = m_workspace.EnterSceneExecutionScope();
        EngineObject target = Resolve<EngineObject>(reference);
        if (target is not ISerializable serializable)
        {
            return [];
        }
        m_workspace.RefreshPlayProperties(target);
        GameScene scene = OwnerScene(target);
        using IDisposable? world = EnterWorld(scene);
        var references = new ScenePropertyReferences(scene, m_workspace, m_interactions);
        if (target is MissingGameComponent component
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
                .Where(static property => property.canRead)
                .Select(property => (property, inspection: DescribeInspection(target, scene, property)))
                .Skip(offset)
                .Take(count)
                .Select(item => CaptureProperty(item.property, item.inspection, references))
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
    public bool IsInspectorPropertyRowVisible(
        SceneObjectKind kind,
        bool hasActivationControl,
        InspectionPropertyState inspection
    ) {
        EnsureActive();
        string name = inspection.name;
        return inspection.isVisible
               && !(kind is SceneObjectKind.Scene or SceneObjectKind.Object && name.Equals("name", StringComparison.OrdinalIgnoreCase))
               && !(hasActivationControl && name is "activeSelf" or "enabled")
               && !(kind == SceneObjectKind.Object && name is "tag" or "layer");
    }

    internal Type ResolveDetachedProperty(
        EngineObject target,
        string property
    ) {
        AuthoringType? declaration = target switch
        {
            MissingGameComponent component => FindDeclaration(component.missingType, SceneObjectKind.Component),
            MissingGameSystem system => FindDeclaration(system.missingType, SceneObjectKind.System),
            _ => null
        };
        if (declaration is null || !declaration.properties.TryGetValue(property, out string? contract)
            || DetachedType(contract) is not { } type
        ) {
            throw new ArgumentException("The current declaration has no such supported property.", nameof(property));
        }
        return type;
    }

    private IReadOnlyList<ScenePropertySnapshot> CaptureDetached(
        EngineObject target,
        AuthoringType declaration,
        byte[] state,
        ScenePropertyReferences references,
        int offset,
        int count
    ) {
        var types = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach ((string name, string contract) in declaration.properties)
        {
            Type? type = DetachedType(contract);
            if (type is not null)
            {
                types.Add(name, type);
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
        List<ScenePropertySnapshot> properties = [];
        foreach ((string name, object? value) in values.Skip(offset).Take(count))
        {
            Type type = types[name];
            EditorValueInspection captured = m_editorValueCodec.InspectValue(value, type, serialization, references);
            var property = new ScenePropertySnapshot(
                new InspectionPropertyState(name),
                m_editorValueCodec.Describe(type, serialization),
                captured.json,
                string.Empty,
                captured
            );
            properties.Add(property);
        }
        return properties;
    }

    private Type? DetachedType(string contract)
        => contract switch
    {
        "Inno.Scene.GameObject" => typeof(GameObject),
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
            return new ScenePropertySnapshot(inspection, contracts, captured.json, string.Empty, captured);
        }
        catch (Exception exception) when (new RetirementFailure(exception).FindPending() is null)
        {
            return new ScenePropertySnapshot(inspection, contracts, null, exception.Message);
        }
    }
}
