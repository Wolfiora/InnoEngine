using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using Inno.Animation;
using Inno.Editor.Interactions;
using Inno.Scripting.Api;

namespace Inno.Editor.Animation;

/// <summary>
/// Describes a runtime binding and supplies its optional editor content.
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
    /// Gets the case-sensitive identifier path used to add this track. The default splits the label
    /// on slashes and removes whitespace from the segments.
    /// </summary>
    public virtual IReadOnlyList<string> menuPath
        => string.Concat(label.Where(static character => !char.IsWhiteSpace(character)))
            .Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Gets the first key value for a numeric track. Null selects an empty extension track with a payload picker.
    /// </summary>
    public virtual AnimationValue? numericInitialValue => null;

    /// <summary>
    /// Gets bindings that cannot coexist with this binding in the same motion.
    /// </summary>
    public virtual IReadOnlyList<string> conflictingBindings => [];

    /// <summary>
    /// Gets the stable IDs and display names of segment transitions implemented by this binding.
    /// The host always provides Step and supplies the curve for each declared transition.
    /// </summary>
    public virtual IReadOnlyDictionary<string, string> transitionModes => FrozenDictionary<string, string>.Empty;

    /// <summary>
    /// Produces the detached payload when a key is recorded.
    /// </summary>
    /// <param name="staged">
    /// The value from the track's picker, when present.
    /// </param>
    /// <returns>
    /// The payload to store in the key, or null to clear the binding.
    /// </returns>
    public virtual AnimationExtensionValue? CreateExtensionKey(AnimationExtensionValue? staged) => staged;

    /// <summary>
    /// Builds the controls used to choose a new extension key value.
    /// </summary>
    /// <param name="content">
    /// Host-owned neutral controls.
    /// </param>
    /// <param name="setValue">
    /// Records the chosen detached payload, or null for a clear key.
    /// </param>
    [ScriptingApiIgnore]
    public virtual void BuildKeyPicker(
        EditorPanelContent content,
        Action<AnimationExtensionValue?> setValue
    ) {}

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
    [ScriptingApiIgnore]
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
    [ScriptingApiIgnore]
    public virtual void BuildSegmentPreview(
        EditorPanelContent content,
        AnimationAsset? owner,
        Func<AnimationExtensionSegment> readSegment
    ) => BuildPreview(content, owner, () => readSegment().left);
}
