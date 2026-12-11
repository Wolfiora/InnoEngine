using System;
using System.Collections.Frozen;
using System.Collections.Generic;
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
    /// Gets the stable IDs and display names of segment transitions implemented by this binding.
    /// The host always provides Hold for extension tracks.
    /// </summary>
    public virtual IReadOnlyDictionary<string, string> transitionModes => FrozenDictionary<string, string>.Empty;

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

    /// <summary>
    /// Builds a clip preview that can render a provider-defined transition across adjacent keys.
    /// </summary>
    /// <param name="content">
    /// The lower preview region owned by the editor.
    /// </param>
    /// <param name="owner">
    /// The canonical asset used for extension reference resolution, when imported.
    /// </param>
    /// <param name="readSegment">
    /// Reads the segment at the current playhead.
    /// </param>
    public virtual void BuildSegmentPreview(
        EditorPanelContent content,
        AnimationAsset? owner,
        Func<AnimationExtensionSegment> readSegment
    ) => BuildPreview(content, owner, () => readSegment().left);
}
