using System;
using System.Reflection;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Shaders;

/// <summary>
/// Contributes an ordinary shader graph to the shared asset creation workflow.
/// </summary>
public abstract class ShaderGraphTemplate : IAuthoringAssetTemplate
{
    Type IAuthoringAssetTemplate.assetType => typeof(ShaderAsset);

    /// <summary>
    /// Creates a fresh detached graph with its target and parameter declarations.
    /// </summary>
    /// <param name="serialization">
    /// Current owner converters.
    /// </param>
    /// <param name="context">
    /// Complete owner reference context.
    /// </param>
    /// <returns>
    /// A graph ready for native serialization and ordinary shader import.
    /// </returns>
    public abstract GraphDocument Create(
        SerializationRegistry serialization,
        SerializationContext context
    );

    AuthoringAssetTemplate IAuthoringAssetTemplate.Describe(Guid typeID)
    {
        ShaderGraphTemplateAttribute menu = GetType().GetCustomAttribute<ShaderGraphTemplateAttribute>(false)
            ?? throw new InvalidOperationException($"Shader template '{GetType().FullName}' has no declaration.");
        return new AuthoringAssetTemplate(menu.id, menu.displayName, ".ishader", "New Shader", 0, 0, false, false, typeID);
    }

    byte[] IAuthoringAssetTemplate.CreateSource(AuthoringAssetScope scope)
        => new GraphDocumentCodec().Encode(Create(scope.serialization, scope.context), scope.serialization);
}
