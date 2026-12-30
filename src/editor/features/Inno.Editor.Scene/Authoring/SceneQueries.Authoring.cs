using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scripting.Api;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneQueries
{
    private (ScriptAuthoringSession session, AuthoringManifest manifest)? m_declarations;

    internal long authoringRevision => authoring?.revision ?? 0;

    internal AuthoringManifest? authoringManifest
    {
        get
        {
            EnsureActive();
            ScriptAuthoringSession? session = authoring;
            if (session?.revision is not { } revision)
            {
                m_declarations = null;
                return null;
            }
            // The public getter deserializes a detached copy. Keep one for scene reads per publication.
            if (m_declarations is { } current && ReferenceEquals(session, current.session)
                && current.manifest.revision == revision
            ) {
                return current.manifest;
            }
            m_declarations = null;
            if (session.manifest is not { } manifest || manifest.revision != revision)
            {
                return null;
            }
            m_declarations = (session, manifest);
            return manifest;
        }
    }

    internal AuthoringType? FindDeclaration(
        TypeRef reference,
        SceneObjectKind kind
    ) => FindDeclaration(authoringManifest, reference, kind);

    internal IEnumerable<AuthoringCommandSnapshot> Commands(EditorObjectReference target)
    {
        if (authoringManifest is not { commands.Count: > 0 } manifest || CaptureAuthoringTarget(target) is not { } snapshot)
        {
            return [];
        }
        if (snapshot.element is not null) return [];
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
