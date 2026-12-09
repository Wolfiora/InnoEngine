using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Resolves text document implementations from the active workspace generation.
/// </summary>
public static class EditorTextDocuments
{
    /// <summary>
    /// Borrows the text adapter for an open document for the duration of the current owner-thread callback.
    /// </summary>
    /// <param name="interactions">
    /// The workspace that hosts the document.
    /// </param>
    /// <param name="document">
    /// The shared document context to resolve.
    /// </param>
    /// <returns>
    /// The active adapter, or null when this is not an available text document.
    /// </returns>
    public static IEditorTextDocumentProvider? Find(
        IEditorInteractionHost interactions,
        EditorDocumentContext document
    ) {
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentNullException.ThrowIfNull(document);
        if (!document.isProviderAvailable) return null;

        foreach ((string id, _, _, _) in interactions.GetModuleDeclarations())
        {
            if (interactions.FindModule(id) is IEditorTextDocumentProvider provider
                && string.Equals(provider.providerID, document.providerID, StringComparison.Ordinal)
            ) {
                return provider;
            }
        }
        return null;
    }
}
