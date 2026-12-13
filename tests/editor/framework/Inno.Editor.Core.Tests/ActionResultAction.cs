using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.result")]
public sealed class ActionResultAction : EditorArgumentAction<string>
{
    protected override EditorActionPresentation Describe(EditorActionArgumentContext<string> context)
        => new EditorActionPresentation(false);

    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
        => context.argument switch
    {
        "cancel" => throw new OperationCanceledException(string.Empty),
        "throw" => throw new InvalidOperationException(string.Empty),
        "reject" => new EditorActionResult(EditorActionStatus.InvalidArguments, "The value was rejected."),
        _ => new EditorActionResult()
    };
}
