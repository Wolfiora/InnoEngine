namespace Inno.Editor.Interactions;

/// <summary>
/// Captures explicit action input from a focused presentation surface without implementing the editing operation.
/// </summary>
/// <remarks>
/// Instances belong to the existing extension generation and use its ordinary constructor dependencies and retirement.
/// Capture runs synchronously on the workspace thread with the generation pinned, both for labels and keyboard dispatch.
/// It must be read-only and must not retain the borrowed context. Feature actions never depend on this binding.
/// </remarks>
public abstract class EditorShortcutArguments
{
    /// <summary>
    /// Reads the focused surface and returns the declared action argument for this invocation.
    /// </summary>
    /// <param name="context">
    /// Borrowed explicit target, ordered selection and interaction area; no execution is requested by capture itself.
    /// </param>
    /// <returns>
    /// A value matching the action argument contract, or null when the surface cannot supply one.
    /// The router consumes the value within this synchronous operation and does not retain it across frames.
    /// </returns>
    public abstract object? Capture(EditorShortcutContext context);
}
