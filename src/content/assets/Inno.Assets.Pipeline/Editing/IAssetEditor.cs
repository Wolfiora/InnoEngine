using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Edits a detached asset inside the authoring process. The host owns the document and its History.
/// </summary>
public interface IAssetEditor
{
    /// <summary>
    /// Gets the concrete native asset types edited by this provider.
    /// </summary>
    IReadOnlyList<Type> assetTypes { get; }

    /// <summary>
    /// Presents the current draft and handles at most one interaction.
    /// </summary>
    /// <param name="context">
    /// One document revision and the input delivered by its owner.
    /// </param>
    /// <returns>
    /// Visible controls and an optional replacement draft. Do not retain the request or its assets.
    /// </returns>
    AssetEditorPage Edit(AssetEditorFrame context);
}

/// <summary>
/// Describes one input to a control in the most recently rendered page.
/// </summary>
/// <param name="control">
/// Stable control identifier, empty for a refresh.
/// </param>
/// <param name="value">
/// Invariant text, selection or gesture phase.
/// </param>
/// <param name="x">
/// Horizontal pointer displacement.
/// </param>
/// <param name="y">
/// Vertical pointer displacement.
/// </param>
/// <param name="width">
/// Available width in logical pixels.
/// </param>
/// <param name="elapsed">
/// Time since the previous frame in seconds.
/// </param>
/// <param name="reference">
/// Selected asset identity.
/// </param>
public sealed record AssetEditorInput(
    string control = "",
    string value = "",
    float x = 0,
    float y = 0,
    float width = 320,
    float elapsed = 0,
    Guid reference = default
) {
    /// <summary>
    /// Gets the completed pointer path in the local coordinate system of a viewport control.
    /// </summary>
    public AssetEditorPoint[] path { get; init; } = [];

    /// <summary>
    /// Gets the pointer phase for a continuous control, separate from its value.
    /// </summary>
    public string? phase { get; init; }

    /// <summary>
    /// Gets the requested semantic operation, exclusively of presentation controls.
    /// </summary>
    [ScriptingApiIgnore]
    public string? command { get; init; }

    /// <summary>
    /// Gets the values in the order declared by the asset command.
    /// </summary>
    [ScriptingApiIgnore]
    public string[] arguments { get; init; } = [];
}

/// <summary>
/// Identifies one sample in a completed editing gesture.
/// </summary>
/// <param name="x">
/// Horizontal coordinate.
/// </param>
/// <param name="y">
/// Vertical coordinate.
/// </param>
public readonly record struct AssetEditorPoint(
    float x,
    float y
);

/// <summary>
/// Describes one mounted asset without transferring its implementation type.
/// </summary>
/// <param name="id">
/// Persistent identity.
/// </param>
/// <param name="typeID">
/// Declared asset type.
/// </param>
/// <param name="path">
/// Mounted path.
/// </param>
public sealed record AssetEditorChoice(
    Guid id,
    Guid typeID,
    string path
);

/// <summary>
/// Describes a host-rendered field or a drawing primitive in logical pixels.
/// </summary>
/// <param name="id">
/// Input routing key.
/// </param>
/// <param name="kind">
/// Control or drawing operation.
/// </param>
/// <param name="label">
/// Visible caption.
/// </param>
/// <param name="value">
/// Current field value or drawing color.
/// </param>
/// <param name="bounds">
/// Geometry or numeric range.
/// </param>
/// <param name="options">
/// Picker labels.
/// </param>
/// <param name="enabled">
/// Whether this item responds to input.
/// </param>
/// <param name="assetID">
/// Referenced texture or selected asset.
/// </param>
/// <param name="choices">
/// Asset identities in option order.
/// </param>
public sealed record AssetEditorItem(
    string id,
    string kind,
    string label,
    string value = "",
    float[]? bounds = null,
    string[]? options = null,
    bool enabled = true,
    Guid assetID = default,
    Guid[]? choices = null
);

/// <summary>
/// Describes one revision of an isolated asset editor.
/// </summary>
/// <param name="items">
/// Ordered presentation instructions.
/// </param>
/// <param name="replacement">
/// Complete native draft after a deliberate edit.
/// </param>
/// <param name="playing">
/// Requests timed refresh while a preview plays.
/// </param>
/// <param name="gesture">
/// Identity of a continuous edit for History.
/// </param>
/// <param name="selection">
/// Referenced asset to select after the interaction.
/// </param>
public sealed record AssetEditorPage(
    AssetEditorItem[] items,
    byte[]? replacement = null,
    bool playing = false,
    string? gesture = null,
    Guid selection = default
) {
    /// <summary>
    /// Gets proposed replacements by field name for a property editor. Values are complete JSON literals.
    /// </summary>
    [ScriptingApiIgnore]
    public Dictionary<string, string>? changes { get; init; }

    /// <summary>
    /// Gets unresolved references found before presenting a detached element.
    /// </summary>
    [ScriptingApiIgnore]
    public Guid[] requiredReferences { get; init; } = [];

    /// <summary>
    /// Gets the result text of a semantic operation.
    /// </summary>
    [ScriptingApiIgnore]
    public string? output { get; init; }
}

/// <summary>
/// Carries immutable document input to its owning authoring worker.
/// </summary>
/// <param name="assetID">
/// Document asset identity.
/// </param>
/// <param name="typeID">
/// Native asset type.
/// </param>
/// <param name="revision">
/// Current draft revision.
/// </param>
/// <param name="data">
/// Native source envelope.
/// </param>
/// <param name="readOnly">
/// Whether changes are prohibited.
/// </param>
/// <param name="choices">
/// Compatible catalog entries.
/// </param>
/// <param name="dependencies">
/// Frozen reference graph.
/// </param>
/// <param name="input">
/// User interaction.
/// </param>
/// <param name="section">
/// A settings path, an empty scene inspector path or null for a native asset.
/// </param>
/// <param name="resolved">
/// Indicates that the host has attempted to resolve all element references.
/// </param>
/// <param name="siblings">
/// Component declarations on the same object, without live scene identities.
/// </param>
/// <param name="referencesOnly">
/// Stops after discovering direct asset references, without invoking an editor.
/// </param>
public sealed record AssetEditorRequest(
    Guid assetID,
    Guid typeID,
    Guid revision,
    byte[] data,
    bool readOnly,
    AssetEditorChoice[] choices,
    AuthoringDependency[] dependencies,
    AssetEditorInput input,
    string? section = null,
    bool resolved = false,
    Guid[]? siblings = null,
    bool referencesOnly = false
) {
    /// <summary>
    /// Gets the bounded field snapshot supplied instead of serialized element data.
    /// </summary>
    public ElementEditorProperty[]? fields { get; init; }

    /// <summary>
    /// Gets the mode of the accompanying element fields.
    /// </summary>
    public ElementEditorMode? elementMode { get; init; }
}
