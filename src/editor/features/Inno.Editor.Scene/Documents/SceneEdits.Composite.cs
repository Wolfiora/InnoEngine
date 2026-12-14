using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Inno.Core.Serialization;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    private readonly ScenePropertySerialization m_scenePropertySerialization = new();

    /// <summary>
    /// Duplicates GameObject subtrees under their source parents with new identities as one History entry.
    /// </summary>
    /// <param name="sources">
    /// The GameObjects to duplicate.
    /// </param>
    /// <param name="historyName">
    /// The user-facing History name.
    /// </param>
    /// <returns>
    /// The duplicate roots in source order.
    /// </returns>
    /// <remarks>
    /// References inside a duplicated subtree point at the duplicate; references outside it are preserved.
    /// </remarks>
    public IReadOnlyList<GameObject> DuplicateGameObjects(
        IReadOnlyList<GameObject> sources,
        string historyName = "Duplicate GameObject"
    ) {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentException.ThrowIfNullOrWhiteSpace(historyName);
        GameObject[] roots = sources.Distinct().ToArray();
        if (roots.Length == 0)
        {
            throw new ArgumentException("A duplicate requires an explicit GameObject.", nameof(sources));
        }
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        foreach (GameObject source in roots)
        {
            if (!source.isRuntimeValid)
            {
                throw new ArgumentException("Every source must be a live GameObject.", nameof(sources));
            }
            m_workspace.EnsureEditable(source.scene);
        }
        var duplicates = new List<GameObject>(roots.Length);
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction(historyName);
        foreach (GameObject source in roots)
        {
            Guid? selectedBefore = GetSelectionID();
            GameObject duplicate = m_sceneSubtreeSerialization.Duplicate(source, m_workspace.serialization, m_workspace.assets);
            RecordWithRollback(
                () => RecordSubtree(
                    historyName,
                    duplicate,
                    existsBefore: false,
                    existsAfter: true,
                    m_sceneSubtreeSerialization.Capture(duplicate, m_workspace.serialization, m_workspace.assets),
                    [],
                    selectedBefore,
                    duplicate.identity.persistentID
                ),
                () =>
                {
                    if (duplicate.isRuntimeValid && !duplicate.scene.DestroyObject(duplicate))
                    {
                        throw new InvalidOperationException("The unrecorded duplicate could not be removed.");
                    }
                }
            );
            duplicates.Add(duplicate);
        }
        transaction.Commit();
        return duplicates;
    }

    /// <summary>
    /// Copies every writable serialized value of a component onto components of the same type as one History entry.
    /// </summary>
    /// <param name="source">
    /// The component whose values are copied.
    /// </param>
    /// <param name="destinations">
    /// The editable components that receive the values.
    /// </param>
    /// <param name="historyName">
    /// The user-facing History name.
    /// </param>
    /// <returns>
    /// The number of destinations whose values changed.
    /// </returns>
    public int CopyComponentValues(
        GameComponent source,
        IReadOnlyList<GameComponent> destinations,
        string historyName = "Copy Component Values"
    ) {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destinations);
        ArgumentException.ThrowIfNullOrWhiteSpace(historyName);
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        if (source.isDestroyed || source is not ISerializable serializable || !m_workspace.scenes.Contains(ResolveOwnerScene(source)))
        {
            throw new ArgumentException("The source is not a current serialized component in this workspace.", nameof(source));
        }
        GameComponent[] targets = destinations.Distinct().Where(target => !ReferenceEquals(target, source)).ToArray();
        if (targets.Length == 0)
        {
            throw new ArgumentException("Copying values requires a destination other than the source.", nameof(destinations));
        }
        foreach (GameComponent target in targets)
        {
            if (target.GetType() != source.GetType())
            {
                throw new ArgumentException(
                    $"Destination type '{target.GetType().FullName}' differs from source type '{source.GetType().FullName}'.",
                    nameof(destinations)
                );
            }
            if (!CanEdit(target))
            {
                throw new InvalidOperationException("Every destination must belong to an editable scene.");
            }
        }
        (string name, Type type, byte[] data)[] values = m_workspace.serialization.GetProperties(serializable)
            .Where(property => IsCopyable(source, property))
            .Select(property => (
                property.name,
                property.propertyType,
                m_scenePropertySerialization.EncodeValue(
                    source,
                    property.GetValue(),
                    property.propertyType,
                    m_workspace.serialization,
                    m_workspace.assets
                )
            ))
            .ToArray();
        if (values.Length == 0)
        {
            return 0;
        }
        int changed = 0;
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction(historyName);
        foreach (GameComponent target in targets)
        {
            Dictionary<string, SerializedProperty> properties = m_workspace.serialization
                .GetProperties((ISerializable)target)
                .ToDictionary(static property => property.name, StringComparer.Ordinal);
            void Apply()
            {
                foreach ((string name, Type type, byte[] data) in values)
                {
                    properties[name].SetValue(
                        m_scenePropertySerialization.DecodeValue(target, data, type, m_workspace.serialization, m_workspace.assets)
                    );
                }
            }
            if (ChangeProperty(target, values[0].name, Apply, historyName))
            {
                changed++;
            }
        }
        transaction.Commit();
        return changed;
    }

    internal void ApplyPropertyAssignmentSet(
        IReadOnlyList<EngineObject> targets,
        IReadOnlyList<ScenePropertyAssignment> assignments,
        string? mergeKey,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(assignments);
        if (assignments.Count == 0)
        {
            throw new ArgumentException("At least one property assignment is required.", nameof(assignments));
        }
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction("Change Properties");
        foreach (ScenePropertyAssignment assignment in assignments)
        {
            ApplyPropertyAssignments(targets, assignment, mergeKey, cancellationToken);
        }
        transaction.Commit();
    }

    private bool IsCopyable(
        EngineObject source,
        SerializedProperty property
    ) => property.canWrite
         && (property.visibility & PropertyVisibility.Serialize) != 0
         && (property.visibility & PropertyVisibility.Deserialize) != 0
         && !m_inspectionMetadata.Describe(source, property.name).isReadOnly;
}
