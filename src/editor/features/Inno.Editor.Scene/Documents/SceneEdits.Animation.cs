using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Scripting.Api;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Checks whether the Editor can submit an animation input change to the exact projected target.
    /// </summary>
    /// <param name="reference">
    /// The exact component reference returned by SceneQueries.
    /// </param>
    /// <param name="change">
    /// The playback identity and observed and requested parameter values.
    /// </param>
    /// <returns>
    /// Null if submission is available, or a rejection explaining the current state.
    /// </returns>
    [ScriptingApiIgnore]
    public SceneEditResult? CheckAnimationParameter(EditorObjectReference reference, ScriptExecutionAnimationParameterChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (PlayOwnerFor(reference)?.Find(reference) is not { kind: SceneObjectKind.Component, isMissing: false })
        {
            return new(SceneEditStatus.TargetUnavailable, "The exact Play animator is unavailable.");
        }
        return change.IsValid()
               ? CheckOwnerAdmission(reference)
               : new(SceneEditStatus.Rejected, "The animation parameter edit is invalid.");
    }

    /// <summary>
    /// Assigns a single input in the worker without replacing its animation playback state.
    /// </summary>
    /// <param name="reference">
    /// The exact component reference returned by SceneQueries.
    /// </param>
    /// <param name="change">
    /// The playback identity and observed and requested parameter values.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the request.
    /// </param>
    /// <returns>
    /// The owning worker's authoritative result.
    /// </returns>
    [ScriptingApiIgnore]
    public ValueTask<SceneEditResult> SetAnimationParameterAsync(
        EditorObjectReference reference,
        ScriptExecutionAnimationParameterChange change,
        CancellationToken cancellationToken = default
    ) {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        if (CheckAnimationParameter(reference, change) is { } rejection)
        {
            return ValueTask.FromResult(rejection);
        }
        PlaySceneHierarchy remote = PlayOwnerFor(reference)!;
        long sequence = remote.NextEditSequence();
        var request = new ScriptExecutionSceneEdit(
            ScriptExecutionSceneEdit.CreateRequestID(sequence),
            sequence,
            ScriptExecutionSceneEditOperation.SetAnimationParameter,
            [ToWorkerTarget(reference)],
            [],
            animationParameter: change
        );
        return SubmitPlayEdit(remote, request, "Set Animation Parameter", cancellationToken);
    }
}
