namespace Inno.Scripting.Reload;

/// <summary>
/// Describes the result of applying one compilation to an active Play world.
/// </summary>
public enum ScriptExecutionPublication
{
    /// <summary>
    /// The worker is staging or restoring a newer checkpoint.
    /// </summary>
    Preparing,
    /// <summary>
    /// The requested revision owns the world, including reuse of an identical revision.
    /// </summary>
    Published,
    /// <summary>
    /// A newer request has displaced this result.
    /// </summary>
    Superseded,
    /// <summary>
    /// Compilation failed and the active generation was retained.
    /// </summary>
    Failed
}
