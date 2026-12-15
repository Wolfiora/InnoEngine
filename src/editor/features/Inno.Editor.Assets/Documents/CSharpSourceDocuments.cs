using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorModule("scripting.csharp-source-documents", order = 170)]
internal sealed class CSharpSourceDocuments(
    AssetPipeline assets,
    SerializationRegistry serialization,
    IEditorInteractionHost interactions
) : AssetTextDocuments(assets, serialization, interactions, PROVIDER_ID, HISTORY, ".cs", "C#", EDIT)
{
    internal const string PROVIDER_ID = "inno.csharp-source";
    internal const string HISTORY = "inno.csharp-source/draft";
    internal const string EDIT = "scripting/edit-csharp-source";
    internal const string LANGUAGE_ID = "inno.csharp";

    /// <inheritdoc/>
    protected override string ReadLanguage(AssetPath path) => LANGUAGE_ID;
}
