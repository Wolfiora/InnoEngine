using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scene.Layers;

namespace Inno.Editor.Scene;

/// <summary>
/// Applies scene-document mutations and records compact, reload-safe inverse data in editor history.
/// </summary>
[EditorModule("scene-edits", order = 210)]
public sealed partial class SceneEdits : EditorModule
{
    private readonly EditorValueCodec m_editorValueCodec = new();
    private readonly InspectionMetadata m_inspectionMetadata = new();
    private readonly EditorSceneWorkspace m_workspace;
    private readonly IEditorInteractionHost m_interactions;
    private readonly SceneQueries m_queries;

    /// <summary>
    /// Creates the scene editing service used by editor actions and drag handlers.
    /// </summary>
    /// <param name="workspace">
    /// The current scene document workspace.
    /// </param>
    /// <param name="interactions">
    /// The current editor interaction runtime.
    /// </param>
    /// <param name="queries">
    /// The current Editor's hierarchy snapshot reader.
    /// </param>
    internal SceneEdits(
        EditorSceneWorkspace workspace,
        IEditorInteractionHost interactions,
        SceneQueries queries
    ) {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(interactions);
        m_workspace = workspace;
        m_interactions = interactions;
        m_queries = queries;
    }

    /// <summary>
    /// Gets whether a scene object belongs to an editable presented scene.
    /// </summary>
    /// <param name="target">
    /// The scene object to inspect.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when its owning scene is writable.
    /// </returns>
    private bool CanEditLocal(EngineObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.identity.runtimeIdentity is not { } registration
            || !ReferenceEquals(m_workspace.localWorld?.FindCommitted<EngineObject>(registration), target)
        ) {
            return false;
        }
        return m_workspace.CanEdit(ResolveOwnerScene(target));
    }

    private GameScene CreateLocalScene()
    {
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        Guid? activeBefore = GetActiveSceneID();
        Guid? selectedBefore = GetSelectionID();
        GameScene scene = m_workspace.CreateScene();
        RecordWithRollback(
            () =>
            {
                EditorSceneWorkspace.SceneDocumentSnapshot snapshot = m_workspace.CaptureDocumentSnapshot(scene);
                RecordDocument(
                    "Create Scene",
                    existsBefore: false,
                    existsAfter: true,
                    snapshot,
                    activeBefore,
                    GetActiveSceneID(),
                    selectedBefore,
                    scene.identity.persistentID
                );
            },
            () =>
            {
                if (!m_workspace.CloseScene(scene))
                {
                    throw new InvalidOperationException("The unrecorded scene could not be removed.");
                }
                m_workspace.RestoreActiveScene(activeBefore);
            }
        );
        return scene;
    }

    private bool CloseLocalScene(GameScene scene)
    {
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        EditorSceneWorkspace.SceneDocumentSnapshot snapshot = m_workspace.CaptureDocumentSnapshot(scene);
        Guid? activeBefore = GetActiveSceneID();
        Guid? selectedBefore = GetSelectionID();
        if (!m_workspace.CloseScene(scene))
        {
            return false;
        }
        RecordWithRollback(
            () => RecordDocument(
                "Close Scene",
                existsBefore: true,
                existsAfter: false,
                snapshot,
                activeBefore,
                GetActiveSceneID(),
                selectedBefore,
                GetSelectionID()
            ),
            () =>
            {
                _ = m_workspace.RestoreDocumentSnapshot(snapshot);
                m_workspace.RestoreActiveScene(activeBefore);
            }
        );
        return true;
    }
}
