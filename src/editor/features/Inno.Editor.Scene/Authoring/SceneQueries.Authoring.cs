using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inno.Assets;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scripting.Api;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneQueries
{
    internal long authoringRevision => authoring?.manifest?.revision ?? 0;

    internal AuthoringType? FindDeclaration(
        TypeRef reference,
        SceneObjectKind kind
    ) => FindDeclaration(authoring?.manifest, reference, kind);

    internal IEnumerable<AuthoringCommandSnapshot> Commands(EditorObjectReference target)
    {
        if (authoring?.manifest is not { } manifest || CaptureAuthoringTarget(target) is not { } snapshot)
        {
            return [];
        }
        if (snapshot.element is { } element)
        {
            AuthoringType? declaration = manifest.types.SingleOrDefault(item => item.id == element.typeID);
            if (declaration is null) return [];
            EngineObject instance = Resolve<EngineObject>(target);
            IReadOnlyDictionary<string, object?> values = ReadDetachedValues(instance, declaration, element.properties);
            Dictionary<string, string> labels = manifest.inspectors.Where(item => item.typeID == element.typeID)
                .ToDictionary(static item => item.property, static item => item.label, StringComparer.Ordinal);
            return declaration.properties
                .Where(
                    pair => (
                        DetachedType(pair.Value) is { } type
                        && type != typeof(GameObject)
                        && !typeof(AssetObject).IsAssignableFrom(type)
                        && DescribeDetached(instance, declaration, pair.Key, values, element.properties, out _)
                            is { isVisible: true, isReadOnly: false }
                    )
                )
                .Select(pair => new AuthoringCommandSnapshot(
                    "property/" + pair.Key,
                    labels.GetValueOrDefault(pair.Key) ?? $"Set {pair.Key} ({pair.Value})",
                    manifest.revision,
                    snapshot.revision
                ));
        }
        return manifest.commands.Select(command => new AuthoringCommandSnapshot(
            command.id,
            command.title,
            manifest.revision,
            snapshot.revision
        ));
    }

    internal AuthoringTargetSnapshot? CaptureAuthoringTarget(EditorObjectReference target)
    {
        using IDisposable operation = EnterQuery(0, 1);
        if (!m_workspace.canPersist
            || m_workspace.localWorld?.FindCommitted<EngineObject>(target.runtimeIdentity) is not { } instance
            || instance.identity.persistentID != target.persistentID || !Capture(instance).isEditable
        ) {
            return null;
        }
        AuthoringElement? element = instance switch
        {
            MissingGameBehavior component => new AuthoringElement(
                component.missingType.stableID,
                component.CaptureSerializedState(),
                new Dictionary<string, string>()
            ),
            MissingGameSystem system => new AuthoringElement(
                system.missingType.stableID,
                system.CaptureSerializedState(),
                new Dictionary<string, string>()
            ),
            _ => null
        };
        if (element is not null)
        {
            string state = JsonSerializer.Serialize(element);
            return new AuthoringTargetSnapshot(Revision(state), state, [], element);
        }
        IReadOnlyList<ScenePropertySnapshot> properties = GetProperties(target);
        string document = JsonSerializer.Serialize(
            properties.Select(
                static property => new
                {
                    property.inspection.name,
                    property.inspection.isReadOnly,
                    property.inspection.isVisible,
                    contract = property.contracts.FirstOrDefault()?.contract,
                    property.json
                }
            )
        );
        return new AuthoringTargetSnapshot(
            Revision(document),
            document,
            properties.ToDictionary(static property => property.inspection.name, StringComparer.Ordinal),
            null
        );
    }

    internal bool HasElementType(
        Guid id,
        bool system
    ) {
        var reference = new TypeRef(id);
        if (m_workspace.types.TryResolve(reference, out Type? type))
        {
            return (system ? typeof(GameSystem) : typeof(GameBehavior)).IsAssignableFrom(type);
        }
        return FindDeclaration(reference, system ? SceneObjectKind.System : SceneObjectKind.Component) is not null;
    }

    internal static AuthoringType? FindDeclaration(
        AuthoringManifest? manifest,
        TypeRef reference,
        SceneObjectKind kind
    ) {
        AuthoringElementKind role = kind == SceneObjectKind.Component ? AuthoringElementKind.Component : AuthoringElementKind.System;
        return manifest?.types.SingleOrDefault(item => item.id == reference.stableID && item.kind == role);
    }

    private ScriptAuthoringSession? authoring
        => m_interactions.TryGetModule(out Inno.Editor.Scripting.IEditorAuthoring? module) ? module?.authoring : null;

    private static long Revision(string document)
        => BinaryPrimitives.ReadInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(document))) & long.MaxValue;

    internal sealed record AuthoringTargetSnapshot(
        long revision,
        string document,
        Dictionary<string, ScenePropertySnapshot> properties,
        AuthoringElement? element
    );
}
