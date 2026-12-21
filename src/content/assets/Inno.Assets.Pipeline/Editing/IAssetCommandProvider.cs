using System;
using System.Collections.Generic;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Optional operations of an isolated asset editor. The host validates replacements and owns undo and save.
/// </summary>
public interface IAssetCommandProvider : IAssetEditor
{
    /// <summary>
    /// Gets commands with unique, stable identifiers for the editor's asset types.
    /// </summary>
    /// <param name="assetType">
    /// One concrete type handled by this editor.
    /// </param>
    /// <returns>
    /// The commands available for this type in the current generation.
    /// </returns>
    IReadOnlyList<AssetCommand> GetCommands(Type assetType);

    /// <summary>
    /// Runs a declared operation on the detached document without generating presentation controls.
    /// </summary>
    /// <param name="context">
    /// The document and its resolved dependencies.
    /// </param>
    /// <param name="id">
    /// The requested command identifier.
    /// </param>
    /// <param name="input">
    /// The caller's command-specific input.
    /// </param>
    /// <returns>
    /// Output and an optional encoded replacement for the unsaved draft.
    /// </returns>
    AssetCommandResult Execute(
        AssetEditorFrame context,
        string id,
        IReadOnlyDictionary<string, string> input
    );
}

/// <summary>
/// Describes an operation exposed by a custom asset editor.
/// </summary>
/// <param name="id">
/// Stable identifier within the editor.
/// </param>
/// <param name="description">
/// Meaning and expected input of this operation.
/// </param>
/// <param name="parameters">
/// Required arguments in invocation order.
/// </param>
public sealed record AssetCommand(
    string id,
    string description,
    params AssetCommandParameter[] parameters
);

/// <summary>
/// Describes one required command argument conveyed as invariant text.
/// </summary>
/// <param name="name">
/// Unique argument name in this command.
/// </param>
/// <param name="kind">
/// Expected representation, for example integer, number, boolean or text.
/// </param>
public sealed record AssetCommandParameter(
    string name,
    string kind
);

/// <summary>
/// Contains the result of a detached asset operation.
/// </summary>
/// <param name="output">
/// Command-specific result text.
/// </param>
/// <param name="replacement">
/// Encoded candidate or null for a read-only operation.
/// </param>
public sealed record AssetCommandResult(
    string output,
    byte[]? replacement = null
);
