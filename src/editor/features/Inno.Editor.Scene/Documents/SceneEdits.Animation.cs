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
    public SceneEditResult? CheckAnimationParameter(
        EditorObjectReference reference,
        AnimationPlaybackParameterEdit change
    ) => CheckAnimationParameter(reference, ToWorkerAnimationParameter(change));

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
        AnimationPlaybackParameterEdit change,
        CancellationToken cancellationToken = default
    ) => SubmitAsync(new SceneEditBatch.AnimationParameter(reference, change), cancellationToken);

    private ValueTask<SceneEditResult> ApplyAnimationParameterAsync(
        EditorObjectReference reference,
        AnimationPlaybackParameterEdit change,
        CancellationToken cancellationToken
    ) {
        ScriptExecutionAnimationParameterChange workerChange = ToWorkerAnimationParameter(change);
        if (CheckAnimationParameter(reference, workerChange) is { } rejection)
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
            animationParameter: workerChange
        );
        return SubmitPlayEditAsync(remote, request, "Set Animation Parameter", cancellationToken);
    }

    private SceneEditResult? CheckAnimationParameter(
        EditorObjectReference reference,
        ScriptExecutionAnimationParameterChange change
    ) {
        if (PlayOwnerFor(reference)?.Find(reference) is not { kind: SceneObjectKind.Component, isMissing: false })
        {
            return new(SceneEditStatus.TargetUnavailable, "The exact Play animator is unavailable.");
        }
        return change.IsValid()
               ? CheckOwnerAdmission(reference)
               : new SceneEditResult(SceneEditStatus.Rejected, "The animation parameter edit is invalid.");
    }

    private static ScriptExecutionAnimationParameterChange ToWorkerAnimationParameter(AnimationPlaybackParameterEdit change)
        => new ScriptExecutionAnimationParameterChange(
            change.controllerID,
            change.playbackID,
            change.parameterID,
            change.isFloat,
            change.before,
            change.after
        );
}
