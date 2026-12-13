using System;
using System.Text.Json;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorHistoryHandler(EditorModuleConfiguration.HISTORY)]
internal sealed class EditorModuleConfigurationHistory(EditorModuleConfiguration configuration) : EditorHistoryHandler
{
    private readonly DataAssetPolicy m_dataAssetPolicy = new();

    /// <inheritdoc/>
    protected override void Validate(EditorHistoryChange change) => configuration.Read(change);

    /// <inheritdoc/>
    protected override EditorHistoryAvailability Query(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        try
        {
            configuration.VerifyHistory(configuration.Read(change), direction);
            return new EditorHistoryAvailability();
        }
        catch (Exception error) when (m_dataAssetPolicy.Recoverable(error) || error is JsonException)
        {
            return new EditorHistoryAvailability(error.Message);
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
            EditorModuleConfiguration.ChangeData data = configuration.Read(change);
            configuration.VerifyHistory(data, direction);
            configuration.ApplyHistory(data, direction);
            return new EditorHistoryResult();
        }
        catch (AggregateException error)
        {
            return StateIntegrityFailure(error.Message);
        }
        catch (Exception error) when (m_dataAssetPolicy.Recoverable(error) || error is JsonException)
        {
            return new EditorHistoryResult(error.Message);
        }
    }
}
