using System;
using System.Collections.Generic;

namespace Inno.Editor.Interactions;

/// <summary>
/// Owns one viewport's active Scene tool state.
/// </summary>
public interface IEditorSceneToolSession : IDisposable
{
    /// <summary>
    /// Describes this tool's screen-space overlay after the mode has prepared the frame.
    /// </summary>
    /// <param name="sample">
    /// The current viewport frame.
    /// </param>
    /// <returns>
    /// Lines in viewport-local logical pixels, drawn over the mode overlay for this frame.
    /// </returns>
    IReadOnlyList<EditorSceneOverlayLine> DescribeOverlay(EditorSceneViewSample sample) => [];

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
    void Cancel(EditorSceneCancelReason reason);
}
