using System.Diagnostics.CodeAnalysis;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

/// <summary>
/// Exposes an existing document owner's text to shared Editor clients.
/// </summary>
/// <remarks>
/// Implement on a generation-scoped Editor module. The provider owns neither a separate document tab
/// nor a second History stack. Calls execute on the Editor owner thread.
/// </remarks>
public interface IEditorTextDocumentProvider
{
    /// <summary>
    /// Gets the identifier of the owner registered with the shared document service.
    /// </summary>
    string providerID { get; }

    /// <summary>
    /// Attempts to capture the open document's detached text and state.
    /// </summary>
    /// <param name="document">
    /// The live document context, borrowed for this invocation.
    /// </param>
    /// <param name="snapshot">
    /// Receives the text and revision when the document can be read.
    /// </param>
    /// <returns>
    /// Whether the document is available.
    /// </returns>
    bool TryRead(
        EditorDocumentContext document,
        [NotNullWhen(true)] out EditorTextSnapshot? snapshot
    );

    /// <summary>
    /// Creates the owning feature's action to replace the captured revision's draft text.
    /// </summary>
    /// <param name="snapshot">
    /// The document and expected revision from the original read.
    /// </param>
    /// <param name="text">
    /// The candidate replacement text.
    /// </param>
    /// <returns>
    /// The action request, or null when the document no longer accepts edits.
    /// </returns>
    EditorActionRequest? CreateEdit(
        EditorTextSnapshot snapshot,
        string text
    );

    /// <summary>
    /// Validates and applies the requested replacements through the provider's own history.
    /// </summary>
    /// <param name="context">
    /// The assignments, cancellation and operation identity.
    /// </param>
    /// <returns>
    /// The outcome of the whole edit.
    /// </returns>
    EditorActionResult ApplyText(EditorActionArgumentContext<EditorTextBatch> context);
}
