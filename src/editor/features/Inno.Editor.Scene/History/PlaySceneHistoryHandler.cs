using System;
using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorHistoryHandler(PlaySceneHistoryHandler.KIND)]
internal sealed class PlaySceneHistoryHandler(SceneEdits edits) : EditorHistoryHandler
{
    internal const string KIND = "scene/play-edit/v1";

    private (EditorHistoryPayload payload, PlaySceneHistoryData data)? m_lastRead;

    /// <inheritdoc/>
    protected override bool requiresAsync => true;

    /// <inheritdoc/>
    protected override void Validate(EditorHistoryChange change) => _ = Read(change);

    /// <inheritdoc/>
    protected override IDisposable? ObserveAvailability(EditorHistoryChange change) => edits.ObservePlayTransition(Read(change));

    /// <inheritdoc/>
    protected override EditorHistoryAvailability Query(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) => edits.CheckPlayTransition(Read(change), direction, out _);

    /// <inheritdoc/>
    protected override EditorHistoryResult Apply(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) => EditorHistoryResult.Failure("A Play edit requires an asynchronous Undo or Redo.");

    /// <inheritdoc/>
    protected override async ValueTask<EditorHistoryResult> ApplyAsync(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        SceneEditResult result = await edits.ApplyPlayTransitionAsync(Read(change), direction).ConfigureAwait(false);
        return result.status switch
        {
            SceneEditStatus.Applied or SceneEditStatus.NoChange => EditorHistoryResult.Success(),
            SceneEditStatus.OutcomeUnknown or SceneEditStatus.Fault => StateIntegrityFailure(result.message!),
            _ => EditorHistoryResult.Failure(result.message!)
        };
    }

    private PlaySceneHistoryData Read(EditorHistoryChange change)
    {
        // Validation, observation and availability share one immutable entry. Recheck disk storage on every read.
        if (m_lastRead is { } last && ReferenceEquals(last.payload, change.payload))
        {
            return last.data;
        }
        PlaySceneHistoryData data = PlaySceneHistoryData.Decode(change.payload.ReadBytes());
        if (!change.payload.isStoredOnDisk)
        {
            m_lastRead = (change.payload, data);
        }
        return data;
    }
}
