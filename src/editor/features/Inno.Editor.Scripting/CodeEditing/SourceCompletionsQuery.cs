using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting;

[EditorQuery("scripting/completions", description = "Reads C# completions at a draft revision. Repeat while pending.")]
internal sealed class SourceCompletionsQuery(
    CSharpTextLanguage language,
    IEditorInteractionHost interactions
) : SourceQuery<EditorTextCompletion>(language, interactions)
{
    /// <inheritdoc/>
    protected override Task<IReadOnlyList<EditorTextCompletion>> ReadAsync(
        CSharpSemanticRevision revision,
        int offset,
        CancellationToken cancellationToken
    ) => revision.CompleteAsync(offset, cancellationToken);
}
