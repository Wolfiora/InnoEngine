using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting;

[EditorAction(
    EditorScripting.RELOAD_SCRIPTING,
    EditorScripting.MAIN_MENU_AREA,
    description = "Restarts project and enabled plugin scripts in a fresh process, reusing unchanged assemblies."
)]
[EditorMenu(
    EditorScripting.RELOAD_SCRIPTING,
    EditorScripting.MAIN_MENU_AREA,
    "Tools/Scripting/Reload Scripts",
    order: 100
)]
internal sealed class ReloadScriptingAction(EditorScripting scripting) : EditorAction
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
        scripting.ReloadScripting();
        return EditorActionResult.Success();
    }
}
