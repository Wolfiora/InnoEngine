using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting;

[EditorQuery("scripting/definition", description = "Reads C# definition at a draft revision. Repeat while pending.")]
internal sealed class SourceDefinitionQuery(
    CSharpTextLanguage language,
    IEditorInteractionHost interactions
) : SourceQuery<SourceDefinition>(language, interactions)
{
    /// <inheritdoc/>
    protected override Task<IReadOnlyList<SourceDefinition>> ReadAsync(
        CSharpSemanticRevision revision,
        int offset,
        CancellationToken cancellationToken
    ) => revision.FindDefinitionsAsync(offset, cancellationToken);
}
