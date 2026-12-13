using System;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Execution;
using Inno.Scripting.Api;

namespace Inno.Editor.Shaders;

public sealed partial class ShaderDocuments
{
    /// <summary>
    /// Resolves the current source file behind a ShaderSource call, including files with failed imports.
    /// </summary>
    /// <param name="node">
    /// A node from the current graph snapshot.
    /// </param>
    /// <param name="entry">
    /// The live source entry when the reference resolves.
    /// </param>
    /// <returns>
    /// Whether the call refers to an unambiguous source file in the asset catalog.
    /// </returns>
    [ScriptingApiIgnore]
    public bool TryGetSourceFunctionFile(
        GraphNodeRecord node,
        out AssetFileEntry entry
    ) {
        ArgumentNullException.ThrowIfNull(node);
        entry = null!;
        if (node.definitionID != "inno.shader.source")
        {
            return false;
        }
        Guid sourceID;
        try
        {
            sourceID = ReadNodeValue(node, "sourceId", Guid.Empty);
        }
        catch (Exception failure) when ((failure is InvalidOperationException or ArgumentException or FormatException)
                                        && new RetirementFailure(failure).FindPending() is null)
        {
            return false;
        }
        return sourceID != Guid.Empty && m_assets.TryGetInfo(sourceID, out AssetInfo? info) && info is not null
               && info.status is not (AssetImportStatus.Missing or AssetImportStatus.Conflict)
               && m_assets.TryGetFileSystemEntry(info.assetPath, out entry) && !entry.isDirectory;
    }
}
