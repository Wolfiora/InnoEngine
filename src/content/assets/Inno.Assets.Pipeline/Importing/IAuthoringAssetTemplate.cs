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
    /// Declares the creation menu without executing project asset creation code.
    /// </summary>
    /// <param name="typeID">
    /// Stable identity of the template's asset type.
    /// </param>
    /// <returns>
    /// A detached menu declaration.
    /// </returns>
    AuthoringAssetTemplate Describe(Guid typeID);

    /// <summary>
    /// Creates and encodes a new asset against the inputs of this invocation.
    /// </summary>
    /// <param name="scope">
    /// Borrowed worker-local serialization and references for this invocation only.
    /// </param>
    /// <returns>
    /// Complete source bytes for the selected template.
    /// </returns>
    byte[] CreateSource(AuthoringAssetScope scope);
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
public sealed record AuthoringAssetTemplate(
    string id,
    string menuPath,
    string extension,
    string defaultName,
    int groupOrder,
    int itemOrder,
    bool separatorBeforeGroup,
    bool showInCreateMenu,
    Guid typeID
);
