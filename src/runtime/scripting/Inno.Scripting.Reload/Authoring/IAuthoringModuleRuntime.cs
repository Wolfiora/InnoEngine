using System;
using System.Collections.Generic;
using Inno.Assets.Pipeline;

namespace Inno.Scripting.Reload;

/// <summary>
/// Runs project editor modules inside the isolated authoring process for one compilation.
/// Dispose stops the generation before other authoring owners are released.
/// </summary>
public interface IAuthoringModuleRuntime : IDisposable
{
    /// <summary>
    /// Starts the generation after its assemblies are published in the worker.
    /// </summary>
    /// <returns>
    /// Detached descriptions in dependency order.
    /// </returns>
    IReadOnlyList<AuthoringModule> Start();

    /// <summary>
    /// Describes the asset reference contracts accepted by a script asset and its base types.
    /// </summary>
    /// <param name="type">
    /// Concrete asset type owned by the current generation.
    /// </param>
    /// <returns>
    /// Editor value contract names for asset reference pickers.
    /// </returns>
    string[] DescribeAssetReferences(Type type);

    /// <summary>
    /// Reads the inspection restrictions of a detached script member.
    /// </summary>
    /// <param name="owner">
    /// Script type in the authoring generation.
    /// </param>
    /// <param name="name">
    /// Declared serialized name.
    /// </param>
    /// <param name="instance">
    /// Restored owner when evaluating conditions, or null during discovery.
    /// </param>
    /// <returns>
    /// Inspection metadata for the declaration or the restored instance.
    /// </returns>
    AuthoringField DescribeField(
        Type owner,
        string name,
        object? instance = null
    );

    /// <summary>
    /// Inspects or prepares replacements on a detached instance from the current script generation.
    /// </summary>
    /// <param name="element">
    /// Current property bytes and requested field names.
    /// </param>
    /// <param name="type">
    /// Component or system declaration owned by this worker.
    /// </param>
    /// <param name="assets">
    /// Request-scoped reference owner.
    /// </param>
    /// <returns>
    /// Neutral rows and detached state. The caller validates the owner before publishing.
    /// </returns>
    AuthoringElement ProjectProperties(
        AuthoringElement element,
        Type type,
        AuthoringAssetScope assets
    );

    /// <summary>
    /// Advances the active editor modules with timing and focus supplied by the editor.
    /// </summary>
    /// <param name="deltaTime">
    /// Elapsed editor time in seconds.
    /// </param>
    /// <param name="totalTime">
    /// The editor clock in seconds.
    /// </param>
    /// <param name="isFocused">
    /// Whether an editor viewport has focus.
    /// </param>
    /// <param name="reply">
    /// Result of the previous interaction, or null while the editor is still processing it.
    /// </param>
    /// <returns>
    /// The next module interaction or an empty payload when idle.
    /// </returns>
    byte[] Update(
        float deltaTime,
        float totalTime,
        bool isFocused,
        byte[]? reply
    );

    /// <summary>
    /// Builds a detached Inspector page with the Editor's value codec.
    /// </summary>
    /// <param name="editor">
    /// The current custom Inspector.
    /// </param>
    /// <param name="request">
    /// Captured fields and control input.
    /// </param>
    /// <param name="assets">
    /// Scoped asset resolver for typed script properties.
    /// </param>
    /// <param name="frame">
    /// Presentation services for this dispatch.
    /// </param>
    /// <returns>
    /// The page and any proposed property changes.
    /// </returns>
    AssetEditorPage PresentInspector(
        IElementPropertyEditor? editor,
        AssetEditorRequest request,
        AuthoringAssetScope assets,
        AssetEditorFrame frame
    );
}
