using System;
using System.Collections.Generic;
using Inno.Core.Serialization;
using Inno.Scene;

namespace Inno.Scene;

/// <summary>
/// Freezes local identities for graph construction without indexing live property access.
/// </summary>
internal sealed class SceneGraphReferenceMap : SceneReferenceScope
{
    private readonly IReadOnlyDictionary<EngineObject, Guid>? m_sourceIDByObject;
    private readonly Dictionary<Guid, EngineObject> m_objectBySourceID = [];

    internal SceneGraphReferenceMap(
        GameScene scene,
        IReadOnlyDictionary<EngineObject, Guid>? sourceIDs = null,
        GameObject? captureRoot = null
    ) : base(scene, captureRoot)
    {
        // Capture callers own the complete map and keep it fixed for this synchronous scope.
        m_sourceIDByObject = sourceIDs;
    }

    /// <inheritdoc/>
    protected override bool TryGetSourceID(
        EngineObject engineObject,
        out Guid sourceID
    ) {
        sourceID = default;
        return m_sourceIDByObject is not null && m_sourceIDByObject.TryGetValue(engineObject, out sourceID);
    }

    /// <inheritdoc/>
    protected override bool TryResolve(
        Guid sourceID,
        out EngineObject? engineObject
    ) => m_objectBySourceID.TryGetValue(sourceID, out engineObject);

    internal void Register(
        Guid sourceID,
        EngineObject engineObject
    ) {
        if (!m_objectBySourceID.TryAdd(sourceID, engineObject)
            && !ReferenceEquals(m_objectBySourceID[sourceID], engineObject)
        ) {
            throw new InvalidOperationException($"Duplicate scene graph local identity '{sourceID}'.");
        }
    }

    internal static bool CanCaptureRetainedMembers(
        GameScene scene,
        IReadOnlyDictionary<EngineObject, Guid> survivors,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        var references = new SceneGraphReferenceMap(scene, survivors);
        using IDisposable scope = references.Enter();
        try
        {
            foreach (EngineObject survivor in survivors.Keys)
            {
                if (survivor is MissingGameComponent or MissingGameSystem)
                {
                    return false;
                }
                if (survivor is GameComponent or GameSystem)
                {
                    _ = serialization.CapturePropertiesData((ISerializable)survivor, context);
                }
            }
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        return true;
    }

    internal Dictionary<Guid, Guid> CaptureRemappedAliases()
    {
        var aliases = new Dictionary<Guid, Guid>();
        foreach ((Guid sourceID, EngineObject engineObject) in m_objectBySourceID)
        {
            Guid persistentID = engineObject.identity.persistentID;
            if (sourceID != persistentID)
            {
                aliases.Add(sourceID, persistentID);
            }
        }
        return aliases;
    }

    internal EngineObject GetRegistered(Guid sourceID)
        => m_objectBySourceID.TryGetValue(sourceID, out EngineObject? engineObject)
           ? engineObject
           : throw new InvalidOperationException(
               $"Scene graph reference alias target '{sourceID}' could not be resolved."
           );
}
