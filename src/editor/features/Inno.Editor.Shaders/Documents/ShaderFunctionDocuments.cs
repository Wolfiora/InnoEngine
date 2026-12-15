using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Rendering.Assets.Authoring;

namespace Inno.Editor.Shaders;

/// <summary>
/// Registers ShaderSource text with the shared asset draft and document lifecycle.
/// </summary>
[EditorModule("rendering.shader-function-documents", order = 170)]
public sealed class ShaderFunctionDocuments : AssetTextDocuments
{
    internal const string HISTORY = "inno.shader-function/draft";
    internal const string LANGUAGE_ID = "inno.shader-source";

    /// <summary>
    /// Identifies the shared document provider for ShaderSource text.
    /// </summary>
    public const string PROVIDER_ID = "inno.shader-function";

    private readonly AssetPipeline m_assets;

    internal ShaderFunctionDocuments(
        AssetPipeline assets,
        SerializationRegistry serialization,
        IEditorInteractionHost interactions
    ) : base(
        assets,
        serialization,
        interactions,
        PROVIDER_ID,
        HISTORY,
        ".ishadersource",
        "ShaderSource",
        ShaderActionIDs.EDIT_SOURCE_TEXT
    )
    {
        m_assets = assets;
    }

    /// <inheritdoc/>
    protected override string ReadLanguage(AssetPath path)
        => m_assets.GetImportSettings(path).value is ShaderSourceImportSettings settings
           && !string.IsNullOrWhiteSpace(settings.languageId)
           ? LANGUAGE_ID
           : string.Empty;
}
