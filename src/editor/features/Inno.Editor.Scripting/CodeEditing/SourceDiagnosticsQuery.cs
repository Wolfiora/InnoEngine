using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting;

[EditorQuery("scripting/diagnostics", description = "Reads C# diagnostics at a draft revision. Repeat while pending.")]
internal sealed class SourceDiagnosticsQuery(
    CSharpTextLanguage language,
    IEditorInteractionHost interactions
) : SourceQuery<EditorTextDiagnostic>(language, interactions)
{
    /// <inheritdoc/>
    protected override async Task<IReadOnlyList<EditorTextDiagnostic>> ReadAsync(
        CSharpSemanticRevision revision,
        int offset,
        CancellationToken cancellationToken
    ) => (await revision.AnalyzeAsync(cancellationToken).ConfigureAwait(false)).diagnostics;
}
