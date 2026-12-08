using System;
using System.Text.Json;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorHistoryHandler(EditorModuleConfiguration.C_HISTORY)]
internal sealed class EditorModuleConfigurationHistory(EditorModuleConfiguration configuration) : EditorHistoryHandler
{
    /// <inheritdoc/>
    protected override void Validate(EditorHistoryChange change) => EditorModuleConfiguration.ChangeData.Read(change);

    /// <inheritdoc/>
    protected override EditorHistoryAvailability Query(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        try
        {
            configuration.VerifyHistory(EditorModuleConfiguration.ChangeData.Read(change), direction);
            return EditorHistoryAvailability.Available();
        }
        catch (Exception error) when (DataAssetDocuments.Recoverable(error) || error is JsonException)
        {
            return EditorHistoryAvailability.Unavailable(error.Message);
        }
    }

    /// <inheritdoc/>
    protected override EditorHistoryResult Apply(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        try
        {
            EditorModuleConfiguration.ChangeData data = EditorModuleConfiguration.ChangeData.Read(change);
            configuration.VerifyHistory(data, direction);
            configuration.ApplyHistory(data, direction);
            return EditorHistoryResult.Success();
        }
        catch (AggregateException error)
        {
            return StateIntegrityFailure(error.Message);
        }
        catch (Exception error) when (DataAssetDocuments.Recoverable(error) || error is JsonException)
        {
            return EditorHistoryResult.Failure(error.Message);
        }
    }
}
