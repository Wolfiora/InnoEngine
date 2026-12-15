using System;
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
        bool savedDocuments = documents.SaveAll();
        try
        {
            edits.SaveOpenScenes();
        }
        catch (Exception exception)
        {
            m_log.Write(LogLevel.Error, "Failed to save open scenes: {0}", [exception]);
            return EditorActionResult.Failure(EditorActionStatus.Failed, "Saving open scenes failed: " + exception.Message);
        }
        return savedDocuments
               ? EditorActionResult.Success()
               : EditorActionResult.Failure(EditorActionStatus.Failed, "One or more Editor documents could not be saved.");
    }
}
