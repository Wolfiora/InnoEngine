using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

/// <summary>
/// Carries a detached scene capture and the supervisor's receipt for its simulation boundary.
/// </summary>
public sealed class ScriptExecutionCheckpoint
{
    internal ScriptExecutionCheckpoint(
        object source,
        ScriptExecutionIdentity identity,
        long frame,
        ScriptExecutionSceneSet sceneSet
    ) {
        this.source = source;
        this.identity = identity;
        this.frame = frame;
        this.sceneSet = sceneSet;
    }

    /// <summary>
    /// Gets the source worker generation of this capture.
    /// </summary>
    public ScriptExecutionIdentity identity { get; }

    internal object source { get; }

    internal long frame { get; }

    internal ScriptExecutionSceneSet sceneSet { get; }
}
