using System;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Captures an editor creation template in the worker that owns its implementation.
/// </summary>
public interface IAuthoringAssetTemplate
{
    /// <summary>
    /// Gets the exact native asset type created by this template.
    /// </summary>
    Type assetType { get; }

    /// <summary>
    /// Encodes the initial asset using the current generation.
    /// </summary>
    /// <param name="services">
    /// Worker-local serialization and reference resolution.
    /// </param>
    /// <param name="typeID">
    /// Stable identity of the template's asset type.
    /// </param>
    /// <returns>
    /// A detached menu declaration and ready-to-write source.
    /// </returns>
    AuthoringAssetTemplate Capture(
        AssetSerializationServices services,
        Guid typeID
    );
}

/// <summary>
/// Describes how the host can create an asset without loading the template assembly.
/// </summary>
/// <param name="id">
/// Stable template identifier.
/// </param>
/// <param name="menuPath">
/// Slash-delimited path below the creation menu.
/// </param>
/// <param name="extension">
/// Native file extension including its leading dot.
/// </param>
/// <param name="defaultName">
/// Initial file name without a numeric suffix or extension.
/// </param>
/// <param name="groupOrder">
/// Top-level category order.
/// </param>
/// <param name="itemOrder">
/// Order within the immediate menu.
/// </param>
/// <param name="separatorBeforeGroup">
/// Whether to add a separator before the top-level category.
/// </param>
/// <param name="showInCreateMenu">
/// Whether the template is visible in the creation menu.
/// </param>
/// <param name="typeID">
/// Stable identity of the template's asset type.
/// </param>
/// <param name="source">
/// Encoded source containing the template's defaults.
/// </param>
public sealed record AuthoringAssetTemplate(
    string id,
    string menuPath,
    string extension,
    string defaultName,
    int groupOrder,
    int itemOrder,
    bool separatorBeforeGroup,
    bool showInCreateMenu,
    Guid typeID,
    byte[] source
);
