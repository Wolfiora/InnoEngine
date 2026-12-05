using Inno.Editor.Interactions;

namespace Inno.Editor.Diagnostics;

[EditorAction(EditorConsoleActionIDs.C_CLEAR, description = "Clears retained Console logs while keeping active diagnostics.")]
internal sealed class ClearConsoleCommand(IEditorConsole console) : EditorAction
{
    /// <summary>
    /// Removes retained Console logs while current diagnostics stay visible until their owners resolve them.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        console.Clear();
        return EditorActionResult.Success();
    }
}
