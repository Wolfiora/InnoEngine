using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.conflict")]
public sealed class OtherConflictingAction : EditorAction<IFormattable>
{
    protected override EditorActionResult Execute(EditorActionContext<IFormattable> context)
        => throw new InvalidOperationException("Ambiguous actions must never execute.");
}
