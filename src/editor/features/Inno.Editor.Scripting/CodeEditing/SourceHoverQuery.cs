using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting;

[EditorQuery("scripting/hover", description = "Reads C# symbol information at a draft revision. Repeat while pending.")]
internal sealed class SourceHoverQuery(
    CSharpTextLanguage language,
    IEditorInteractionHost interactions
) : SourceQuery<string>(language, interactions)
{
    /// <inheritdoc/>
    protected override async Task<IReadOnlyList<string>> ReadAsync(
        CSharpSemanticRevision revision,
        int offset,
        CancellationToken cancellationToken
    ) {
        string? text = await revision.HoverAsync(offset, cancellationToken).ConfigureAwait(false);
        return text is null ? [] : [text];
    }
}
