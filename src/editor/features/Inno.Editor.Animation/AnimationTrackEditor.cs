using System;
using Inno.Animation;
using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

/// <summary>
/// Supplies neutral editor content for a provider-owned extension track.
/// </summary>
public abstract class AnimationTrackEditor
{
    /// <summary>
    /// Gets the stable binding recognized by this editor and its runtime consumer.
    /// </summary>
    public abstract string bindingID { get; }

    /// <summary>
    /// Gets the track name displayed in the clip editor.
    /// </summary>
    public abstract string label { get; }

    /// <summary>
    /// Builds the controls used to choose the value for a new key.
    /// </summary>
    /// <param name="content">
    /// Host-owned neutral controls.
    /// </param>
    /// <param name="setValue">
    /// Records the chosen detached payload, or null for a clear key.
    /// </param>
    public abstract void BuildKeyPicker(
        EditorPanelContent content,
        Action<AnimationExtensionValue?> setValue
    );

    /// <summary>
    /// Builds a preview for this binding in the current workspace.
    /// </summary>
    /// <param name="content">
    /// The lower preview region owned by the editor.
    /// </param>
    /// <param name="owner">
    /// The canonical asset used for extension reference resolution, when imported.
    /// </param>
    /// <param name="readKey">
    /// Reads the held key at the playhead from the current draft.
    /// </param>
    public virtual void BuildPreview(
        EditorPanelContent content,
        AnimationAsset? owner,
        Func<AnimationExtensionKey?> readKey
    ) {}
}
