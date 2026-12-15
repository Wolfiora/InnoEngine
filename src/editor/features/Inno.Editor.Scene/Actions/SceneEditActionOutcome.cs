using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

internal sealed class SceneEditActionOutcome
{
    internal EditorActionAvailability Availability(SceneEditResult? failure)
        => failure is null
           ? EditorActionAvailability.available
           : EditorActionAvailability.Refused(MapStatus(failure.status), failure.message ?? "The scene edit was refused.");

    internal EditorActionResult Complete(
        ValueTask<SceneEditResult> edit,
        EditorObjectReference[]? targets = null
    ) => edit.IsCompletedSuccessfully
         ? AsActionResult(edit.Result, targets)
         : EditorActionResult.Pending(CompleteAsync(edit, targets));

    private static async Task<EditorActionResult> CompleteAsync(
        ValueTask<SceneEditResult> edit,
        EditorObjectReference[]? targets
    ) => AsActionResult(await edit.ConfigureAwait(false), targets);

    private static EditorActionResult AsActionResult(
        SceneEditResult result,
        EditorObjectReference[]? targets
    ) {
        if (!result.succeeded)
        {
            return EditorActionResult.Failure(MapStatus(result.status), result.message ?? "The scene edit failed.");
        }
        EditorObjectReference[] confirmed = targets ?? result.createdObjects.ToArray();
        if (result.savedAssetPath is { } path)
        {
            return EditorActionResult.SuccessWithValues(
                new Dictionary<string, string> { [SceneActionIDs.PATH_VALUE] = path },
                confirmed
            );
        }
        return result.changedObjectCount is int count
               ? EditorActionResult.SuccessWithValues(
                   new Dictionary<string, string> { ["changed"] = count.ToString(CultureInfo.InvariantCulture) },
                   confirmed
               )
               : EditorActionResult.Success(confirmed);
    }

    private static EditorActionStatus MapStatus(SceneEditStatus status)
        => status switch
        {
            SceneEditStatus.Rejected => EditorActionStatus.Rejected,
            SceneEditStatus.Conflict => EditorActionStatus.Conflict,
            SceneEditStatus.TargetUnavailable => EditorActionStatus.TargetUnavailable,
            SceneEditStatus.Canceled => EditorActionStatus.Canceled,
            SceneEditStatus.OutcomeUnknown => EditorActionStatus.OutcomeUnknown,
            _ => EditorActionStatus.Fault
        };
}
