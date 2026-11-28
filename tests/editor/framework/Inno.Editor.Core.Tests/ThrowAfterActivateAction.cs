using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.throw-after-activate", "tests/throw-after-activate")]
public sealed class ThrowAfterActivateAction : EditorAction
{
    public static int cancelCount;

    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        Activate(context);
        throw new InvalidOperationException("Injected action execution failure.");
    }

    protected override void OnCancelled() => cancelCount++;
}
