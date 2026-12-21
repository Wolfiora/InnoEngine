using System;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorQuery("assets/commands", description = "Lists plugin commands and the current revision of an open asset draft.")]
internal sealed class AssetCommandsQuery(DataAssetDocuments documents) : EditorQuery<Guid, AssetCommands>
{
    /// <inheritdoc/>
    protected override AssetCommands Capture(EditorQueryContext<Guid> context)
        => documents.Commands(context.argument, context.offset, context.count);
}

internal sealed record AssetCommands(
    long generation,
    Guid revision,
    bool readOnly,
    AssetCommand[] commands
);
