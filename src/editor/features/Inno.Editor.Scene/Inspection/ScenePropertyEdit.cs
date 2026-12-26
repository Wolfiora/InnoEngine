using System;
using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

/// <summary>
/// Binds updates to one captured field and one undo boundary. Use on the Editor owner thread.
/// </summary>
public sealed class ScenePropertyEdit : IDisposable
{
    private readonly SceneEdits m_edits;
    private readonly IEditorInteractionHost m_actions;
    private readonly ScenePropertySnapshot m_property;
    private readonly EditorEditGesture m_gesture;
    private bool m_started;

    internal ScenePropertyEdit(
        SceneEdits edits,
        IEditorInteractionHost actions,
        ScenePropertySnapshot property
    ) {
        m_edits = edits;
        m_actions = actions;
        m_property = property;
        m_gesture = new EditorEditGesture(actions, "Change " + property.inspection.name);
    }

    /// <summary>
    /// Sends an absolute value. Running Play consumes accepted updates at simulation boundaries.
    /// </summary>
    /// <typeparam name="T">
    /// Declared field type.
    /// </typeparam>
    /// <param name="value">
    /// Latest absolute replacement.
    /// </param>
    /// <returns>
    /// Admission result. Commit reports the final owner outcome.
    /// </returns>
    public EditorActionResult Update<T>(T value)
    {
        ScenePropertyAssignment assignment = m_edits.Assign(m_property, value);
        if (m_started && !m_property.isProjected)
        {
            assignment.expectedJson = null;
        }
        EditorActionRequest request = m_actions.CreateRequest(SceneActionIDs.SET_PROPERTY, assignment, [m_property.target]);
        EditorActionResult result = m_gesture.Execute(request);
        m_started |= result.accepted;
        return result;
    }

    /// <summary>
    /// Ends the gesture with one history entry when changed.
    /// </summary>
    /// <returns>
    /// The final owner receipt.
    /// </returns>
    public Task<EditorActionResult> CommitAsync() => Complete(m_gesture.Commit());

    /// <summary>
    /// Requests rollback without overwriting intervening changes.
    /// </summary>
    /// <returns>
    /// The rollback receipt.
    /// </returns>
    public Task<EditorActionResult> CancelAsync() => Complete(m_gesture.Cancel());

    /// <inheritdoc/>
    public void Dispose() => m_gesture.Dispose();

    private static Task<EditorActionResult> Complete(EditorActionResult result) => result.completion ?? Task.FromResult(result);
}
