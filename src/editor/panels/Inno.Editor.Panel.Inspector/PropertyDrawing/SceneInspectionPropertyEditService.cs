using System;
using Inno.Editor.ImGui;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Panel.Inspector;

/// <summary>
/// Adapts generic inspection property edits to compact Scene history records.
/// </summary>
internal sealed class SceneInspectionPropertyEditService : IInspectionPropertyEditService
{
    private readonly SceneEdits m_edits;
    private readonly EditorInteractions m_interactions;

    /// <summary>
    /// Creates the Scene property edit adapter.
    /// </summary>
    /// <param name="edits">
    /// The Scene editing service that owns Undo/Redo recording.
    /// </param>
    /// <param name="interactions">
    /// The shared action owner used by this presentation.
    /// </param>
    internal SceneInspectionPropertyEditService(
        SceneEdits edits,
        EditorInteractions interactions
    ) {
        ArgumentNullException.ThrowIfNull(edits);
        m_edits = edits;
        m_interactions = interactions;
    }

    /// <inheritdoc/>
    public object? CreateDraft(
        object owner,
        string propertyName,
        object? value
    ) => m_edits.CapturePropertyValue((EngineObject)owner, propertyName);

    /// <inheritdoc/>
    public bool ChangeProperty(
        object owner,
        string propertyName,
        object? value,
        string historyName,
        string? mergeKey,
        string? componentName
    ) {
        ArgumentNullException.ThrowIfNull(owner);
        EngineObject sceneObject = owner as EngineObject
            ?? throw new ArgumentException($"Scene property edits require an '{typeof(EngineObject).FullName}' owner.", nameof(owner));
        ScenePropertyAssignment assignment = m_edits.CreatePropertyAssignment(sceneObject, propertyName, value, componentName);
        EditorActionRequest request = m_interactions.CreateRequest(
            SceneActionIDs.C_SET_PROPERTY,
            assignment,
            [EditorObjectReference.Capture(sceneObject)]
        );
        EditorActionResult result = EditorUISession.current.widgets.ExecuteEdit(m_interactions, request);
        if (!result.succeeded)
        {
            throw new InvalidOperationException(result.message);
        }
        return true;
    }
}
