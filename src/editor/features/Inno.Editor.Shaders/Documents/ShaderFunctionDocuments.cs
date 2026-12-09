using System;
using System.Text;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Rendering.Assets.Authoring;
using Inno.Scripting.Api;

namespace Inno.Editor.Shaders;

/// <summary>
/// Registers ShaderSource text with the shared asset draft and document lifecycle.
/// </summary>
[EditorModule("rendering.shader-function-documents", order: 170)]
public sealed class ShaderFunctionDocuments : EditorModule
{
    internal const string HISTORY = "inno.shader-function/draft";

    /// <summary>
    /// Identifies the shared document provider for ShaderSource text.
    /// </summary>
    public const string PROVIDER_ID = "inno.shader-function";

    private static readonly UTF8Encoding UTF8 = new(false, true);
    private readonly AssetPipeline m_assets;

    internal ShaderFunctionDocuments(
        AssetPipeline assets,
        SerializationRegistry serialization,
        IEditorInteractionHost interactions
    ) {
        m_assets = assets;
        this.drafts = new(
            assets,
            serialization,
            interactions,
            PROVIDER_ID,
            HISTORY,
            ".ishadersource",
            "ShaderSource",
            bytes => UTF8.GetString(bytes),
            text => UTF8.GetBytes(text)
        );
    }

    /// <summary>
    /// Gets the workspace-owned text drafts, keyed by persistent source identity.
    /// </summary>
    [ScriptingApiIgnore]
    public AssetDraftDocuments<string> drafts { get; }

    /// <summary>
    /// Gets the configured source frontend language identifier, when assigned by the importer settings.
    /// </summary>
    /// <param name="path">
    /// The mounted ShaderSource asset.
    /// </param>
    /// <returns>
    /// The frontend identifier or an empty string when no language is configured.
    /// </returns>
    [ScriptingApiIgnore]
    public string ReadLanguage(AssetPath path)
        => m_assets.GetImportSettings(path).value is ShaderSourceImportSettings settings ? settings.languageId : string.Empty;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context) => drafts.Start();

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context) => drafts.Update();

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context) => drafts.Dispose();
}
