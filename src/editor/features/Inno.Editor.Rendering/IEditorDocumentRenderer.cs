using System;
using Inno.Core.Identity;

namespace Inno.Editor.Rendering;

/// <summary>
/// Supplies detached views from the isolated generation that owns the document's rendering model.
/// </summary>
public interface IEditorDocumentRenderer
{
    /// <summary>
    /// Gets whether an open scene or game viewport is using this generation.
    /// Asset providers can share its preparation without opening a worker on their own.
    /// </summary>
    bool hasViewports { get; }

    /// <summary>
    /// Gets the current inputs for detached creation receipts, or null while publication is unavailable.
    /// Compare on the Editor owner thread before consuming a receipt after its view has closed.
    /// </summary>
    long? authoringVersion { get; }

    /// <summary>
    /// Polls or requests a view of the current authored content without waiting for a worker.
    /// </summary>
    /// <param name="context">
    /// Current document, camera and target dimensions. The context may only be used in this call.
    /// </param>
    /// <returns>
    /// The current view or a display-only image while the requested revision is unavailable.
    /// </returns>
    EditorDocumentRenderResult Render(EditorViewportContext context);

    /// <summary>
    /// Polls a detached asset preview or a request for the generation's creation templates.
    /// </summary>
    /// <param name="id">
    /// Stable resource identity for this request stream.
    /// </param>
    /// <param name="size">
    /// Requested output dimensions, in pixels.
    /// </param>
    /// <param name="description">
    /// Immutable asset descriptor for the published provider.
    /// </param>
    /// <param name="includeAuthoringInputs">
    /// Allow the current provider to request detached authoring properties during this exchange.
    /// </param>
    /// <returns>
    /// The last matching receipt, optional pixels and any provider error.
    /// </returns>
    (ReadOnlyMemory<byte> result, EditorViewportComposition? image, string? error) RenderAsset(
        string id,
        (int width, int height) size,
        ReadOnlyMemory<byte> description,
        bool includeAuthoringInputs = false
    );

    /// <summary>
    /// Resolves a sampled object only within the active editing world.
    /// </summary>
    /// <param name="id">
    /// Persistent address from the displayed snapshot.
    /// </param>
    /// <returns>
    /// The corresponding live object, or null if it has disappeared.
    /// </returns>
    IdentityObject? Resolve(Guid id);

    /// <summary>
    /// Forgets a closed viewport and its pending image.
    /// </summary>
    /// <param name="viewportID">
    /// Stable panel address.
    /// </param>
    void Release(string viewportID);
}
