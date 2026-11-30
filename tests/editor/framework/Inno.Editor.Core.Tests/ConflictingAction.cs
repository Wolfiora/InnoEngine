using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.conflict")]
public sealed class ConflictingAction : EditorAction<IComparable>
{
    protected override EditorActionResult Execute(EditorActionContext<IComparable> context)
        => throw new InvalidOperationException("Ambiguous actions must never execute.");
}
