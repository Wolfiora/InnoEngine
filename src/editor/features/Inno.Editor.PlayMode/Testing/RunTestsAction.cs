using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorAction(
    PlayModeInteractionIDs.C_TEST_RUN,
    description = "Runs the project tests whose identity contains the filter; Play tests use paused, seeded previews. "
                  + "Fails when any test fails; read test/results for details."
)]
internal sealed class RunTestsAction(
    EditorTestModule tests,
    EditorPreviewModule previews,
    IEditorPlayMode playMode
) : EditorArgumentAction<EditorTestRun>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<EditorTestRun> context)
        => playMode.isPlaying
           ? EditorActionAvailability.Unavailable("Exit Play Mode before running project tests.")
           : EditorActionAvailability.available;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<EditorTestRun> context)
    {
        IReadOnlyList<EditorTestResult> results = tests.Run(context.argument.filter ?? string.Empty, previews);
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
