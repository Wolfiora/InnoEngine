using System;
using System.Collections.Generic;
using System.Globalization;
using Inno.Animation;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Animation;

[EditorAction(
    "animation/convert-legacy-playback",
    description = "Recovers a missing PropertyAnimator's controller and target for explicit playback."
)]
internal sealed class RecoverPropertyAnimatorAction(AnimationDocuments documents) : EditorAction<MissingGameComponent>
{
    private static readonly Guid LEGACY_TYPE_ID = new("a63fea47-1abc-43c7-89a9-76ab8872adbc");

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<MissingGameComponent> context)
        => context.target is { isDestroyed: false } missing && missing.missingType.stableID == LEGACY_TYPE_ID
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Select a missing PropertyAnimator.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<MissingGameComponent> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        if (context.target is not { isDestroyed: false } missing || missing.missingType.stableID != LEGACY_TYPE_ID)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The original PropertyAnimator data is unavailable.");
        }
        try
        {
            (AnimationAsset? controller, bool enabled) = documents.ReadPropertyAnimator(missing);
            if (controller is not { isMissing: false })
            {
                return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The original Animation asset is missing or unassigned.");
            }
            GameObject owner = missing.gameObject;
            var values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["assetID"] = controller.identity.persistentID.ToString("D"),
                ["assetPath"] = controller.assetPath.ToString(),
                ["sceneID"] = owner.scene.identity.persistentID.ToString("D"),
                ["objectID"] = owner.identity.persistentID.ToString("D"),
                ["enabled"] = enabled ? "true" : "false",
                ["replacement"] = "Animation.Play(controller, new AnimationTarget(gameObject.identity))"
            };
            context.cancellationToken.ThrowIfCancellationRequested();
            if (enabled && documents.StartRecoveredPlayback(owner, controller) is { } handle)
            {
                values["generation"] = handle.runtimeGeneration.ToString(CultureInfo.InvariantCulture);
                values["playback"] = handle.value.ToString(CultureInfo.InvariantCulture);
            }
            return EditorActionResult.SuccessWithValues(values, EditorObjectReference.Capture(owner));
        }
        catch (Exception error) when (AnimationDocuments.IsRecoverable(error))
        {
            return EditorActionResult.Failure(
                EditorActionStatus.Unavailable,
                $"The original controller could not be recovered: {error.Message}"
            );
        }
    }
}
