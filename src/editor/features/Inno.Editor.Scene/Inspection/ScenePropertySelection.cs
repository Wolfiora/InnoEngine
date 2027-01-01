using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

/// <summary>
/// Binds a common field to its exact selection. Each projected owner retains its own comparison value.
/// </summary>
/// <param name="targets">
/// Ordered owners of the field.
/// </param>
/// <param name="property">
/// Primary field.
/// </param>
/// <param name="peers">
/// Corresponding fields on the remaining owners.
/// </param>
public sealed class ScenePropertySelection(
    EditorObjectReference[] targets,
    ScenePropertySnapshot property,
    ScenePropertySnapshot[]? peers = null
) {
    /// <summary>
    /// Prepares one transactional action, preserving unedited components on each selected owner.
    /// </summary>
    /// <param name="json">
    /// Replacement for the primary field.
    /// </param>
    /// <param name="componentName">
    /// Optional component key for document edits.
    /// </param>
    /// <param name="replacePeer">
    /// Applies the same operation to a peer's own captured value.
    /// </param>
    /// <returns>
    /// The registered action and its argument for this selection.
    /// </returns>
    public (string action, object value) Prepare(
        string json,
        string? componentName = null,
        Func<ScenePropertySnapshot, string>? replacePeer = null
    ) {
        ScenePropertyAssignment assignment = PropertyAssignment(property, json);
        string action = SceneActionIDs.SET_PROPERTY;
        object value = assignment;
        if (targets.Length > 1)
        {
            action = SceneActionIDs.SET_PROPERTIES;
            if (property.isProjected)
            {
                if (peers is null || peers.Length != targets.Length - 1)
                {
                    throw new InvalidOperationException("The projected property selection changed.");
                }
                var replacements = new ScenePropertyAssignment[targets.Length];
                assignment.targetID = property.target.persistentID;
                replacements[0] = assignment;
                for (int i = 0; i < peers.Length; i++)
                {
                    ScenePropertySnapshot peer = peers[i];
                    replacements[i + 1] = PropertyAssignment(peer, replacePeer?.Invoke(peer) ?? json);
                    replacements[i + 1].targetID = peer.target.persistentID;
                }
                value = new ScenePropertyAssignments { assignments = replacements };
            }
            else
            {
                if (property.requiresAuthoring)
                {
                    // Each owner supplies its own unchanged siblings when replacing one numeric member.
                    assignment.expectedJson = null;
                }
                assignment.componentName = componentName;
                value = new ScenePropertyAssignments { assignments = [assignment] };
            }
        }
        return (action, value);
    }

    internal static ScenePropertyAssignment PropertyAssignment(
        ScenePropertySnapshot property,
        string json
    ) => new()
    {
        property = property.inspection.name,
        valueContract = property.contracts[0].contract,
        expectedJson = property.isProjected || property.requiresAuthoring ? property.json : null,
        json = json
    };
}
