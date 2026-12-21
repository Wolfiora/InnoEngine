using System;
using System.Linq;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

[EditorQuery("documents/text", description = "Reads an open text document by document ID, including its current revision.")]
internal sealed class TextDocumentQuery(IEditorInteractionHost interactions) : EditorQuery<Guid, EditorTextSnapshot>
{
    /// <inheritdoc/>
    protected override EditorTextSnapshot Capture(EditorQueryContext<Guid> context)
    {
        EditorDocumentContext? document = interactions.documents.documents.FirstOrDefault(item => item.documentID == context.argument);
        if (document is null || new EditorTextDocuments().Find(interactions, document) is not { } provider
            || !provider.TryRead(document, out EditorTextSnapshot? snapshot)
        ) {
            throw new ArgumentException("Open a text document before reading its contents.");
        }
        return snapshot;
    }
}
