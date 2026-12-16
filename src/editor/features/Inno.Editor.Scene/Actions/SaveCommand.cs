using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(SceneActionIDs.SAVE, description = "Saves open scenes and unsaved Editor documents.")]
[EditorMenu(SceneActionIDs.SAVE, "editor/main-menu", "File/Save", order: 100)]
[EditorShortcut(SceneActionIDs.SAVE, KeyCode.S, primary: true)]
internal sealed class SaveCommand(
    SceneQueries queries,
    SceneEdits edits,
    IEditorDocumentService documents,
    LogRouter logs
) : EditorAction
{
    private readonly Logger m_log = (logs ?? throw new ArgumentNullException(nameof(logs))).CreateLogger<SaveCommand>();

    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => edits.canPersistDocuments
           && (queries.GetAuthoringScenes(count: 1).Count != 0 || documents.documents.Any(static document => document.isDirty))
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("No open scene or unsaved document can be saved in this Editor session.");

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        if (!edits.canPersistDocuments)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "Saving requires the authoring workspace.");
        }
        int savedDocuments = 0;
        List<string> failures = [];
        foreach (EditorDocumentContext document in documents.documents.ToArray())
        {
            if (context.cancellationToken.IsCancellationRequested)
            {
                break;
            }
            if (!document.isDirty)
            {
                continue;
            }
            try
            {
                if (documents.Save(document.documentID))
                {
                    savedDocuments++;
                }
                else
                {
                    failures.Add($"Document '{document.assetPath}' could not be saved.");
                }
            }
            catch (Exception exception)
            {
                m_log.Write(LogLevel.Error, "Failed to save Editor document '{0}': {1}", [document.assetPath, exception]);
                failures.Add($"Document '{document.assetPath}' could not be saved: {exception.Message}");
            }
        }
        (SceneEditResult sceneResult, int savedScenes) = edits.SaveOpenScenes(context.cancellationToken);
        if (sceneResult.succeeded && failures.Count == 0)
        {
            return EditorActionResult.Success();
        }

        if (sceneResult.message is { } reason)
        {
            failures.Add(sceneResult.status == SceneEditStatus.Canceled ? "Canceled before the next save." : reason);
        }
        return EditorActionResult.Failure(
            sceneResult.status == SceneEditStatus.Canceled ? EditorActionStatus.Canceled : EditorActionStatus.Failed,
            $"Confirmed saves: {savedDocuments} document(s), {savedScenes} scene(s). {string.Join(" ", failures)}"
        );
    }
}
