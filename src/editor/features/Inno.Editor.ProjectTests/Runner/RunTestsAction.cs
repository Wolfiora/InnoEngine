using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;

namespace Inno.Editor.ProjectTests;

[EditorAction(
    "test/run",
    description = "Runs the project tests whose identity contains the filter; Play tests use paused, seeded previews. "
                  + "Fails when no tests match or any test fails; read test/results for details."
)]
internal sealed class RunTestsAction(
    EditorTestModule tests,
    IEditorInteractionHost interactions
) : EditorArgumentAction<EditorTestRun>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<EditorTestRun> context)
        => interactions.TryGetModule(out IEditorPlayMode? playMode) && playMode is { isPlaying: true }
           ? EditorActionAvailability.Unavailable("Exit Play Mode before running project tests.")
           : EditorActionAvailability.available;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<EditorTestRun> context)
    {
        if (context.argument.expectedGeneration != System.Guid.Empty && context.argument.expectedGeneration != tests.generation)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The project test catalog changed. Refresh test/list.");
        }
        string filter = context.argument.filter ?? string.Empty;
        (int discovered, int matched, IReadOnlyList<EditorTestResult> results) = tests.Run(
            filter,
            context.cancellationToken
        );
        if (matched == 0)
        {
            string outcome = discovered == 0
                             ? "No project tests were discovered."
                             : $"No project tests matched filter '{filter}'.";
            string repair = discovered == 0
                            ? "Add a public [EditorTest] or [PlayTest] method."
                            : $"Adjust the filter '{filter}'.";
            string totals = $"Discovered {discovered.ToString(CultureInfo.InvariantCulture)}; "
                            + $"matched {matched.ToString(CultureInfo.InvariantCulture)}; "
                            + $"total {results.Count.ToString(CultureInfo.InvariantCulture)}; passed 0; failed 0.";
            return EditorActionResult.Failure(
                EditorActionStatus.Failed,
                $"{outcome} {repair} Inspect test/list. {totals}"
            );
        }

        int failed = results.Count(static result => !result.passed);
        var values = new Dictionary<string, string>
        {
            ["total"] = results.Count.ToString(CultureInfo.InvariantCulture),
            ["passed"] = (results.Count - failed).ToString(CultureInfo.InvariantCulture),
            ["failed"] = failed.ToString(CultureInfo.InvariantCulture)
        };
        return failed == 0
               ? EditorActionResult.SuccessWithValues(values)
               : EditorActionResult.Failure(
                   EditorActionStatus.Failed,
                   $"{failed} of {results.Count} tests failed: "
                   + string.Join(
                       "; ",
                       results.Where(static result => !result.passed).Select(static result => result.id + ": " + result.message)
                   )
               );
    }
}
