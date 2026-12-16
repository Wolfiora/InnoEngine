using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting;

[EditorAction(
    EditorScripting.RECOMPILE_SCRIPTING,
    EditorScripting.MAIN_MENU_AREA,
    description = "Rebuilds the scripting generation and resets project and enabled plugin script state, even without source changes."
)]
[EditorMenu(
    EditorScripting.RECOMPILE_SCRIPTING,
    EditorScripting.MAIN_MENU_AREA,
    "Tools/Scripting/Recompile Scripts",
    order: 90
)]
internal sealed class RecompileScriptingAction(EditorScripting scripting) : EditorAction
{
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
        => scripting.canReload
        ? EditorActionAvailability.available
        : EditorActionAvailability.Unavailable("Scripts cannot reload while compilation, Play Mode, or a previous generation is active.");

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
        scripting.RecompileScripting();
        return EditorActionResult.Success();
    }
}
