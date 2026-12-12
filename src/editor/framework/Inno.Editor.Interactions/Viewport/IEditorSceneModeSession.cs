using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Owns one viewport's active Scene mode state.
/// </summary>
public interface IEditorSceneModeSession : IDisposable
{
    /// <summary>
    /// Describes the view produced for the current frame.
    /// </summary>
    /// <param name="sample">
    /// The current viewport sample.
    /// </param>
    /// <returns>
    /// The rendering and presentation plan.
    /// </returns>
    EditorSceneViewPlan DescribeView(EditorSceneViewSample sample);

    /// <summary>
    /// Determines whether the active tool receives uncaptured input before the mode.
    /// </summary>
    /// <param name="input">
    /// The input being routed.
    /// </param>
    /// <returns>
    /// True to give the active tool first refusal; false to route directly to the mode.
    /// </returns>
    bool RouteTool(EditorSceneInput input) => true;

    /// <summary>
    /// Handles one immutable input event on the Editor owner thread.
    /// </summary>
    /// <param name="input">
    /// The input to process.
    /// </param>
    /// <returns>
    /// The routing, focus and pointer capture response.
    /// </returns>
    EditorSceneInputResult HandleInput(EditorSceneInput input);

    /// <summary>
    /// Discards transient input state before a transition or disposal.
    /// </summary>
    /// <param name="reason">
    /// The event that cancelled the interaction.
    /// </param>
    /// <remarks>
    /// Release any preview resources tied to a replaced output on preview retirement.
    /// Dispose releases all remaining session-owned resources.
    /// </remarks>
    void Cancel(EditorSceneCancelReason reason);
}
