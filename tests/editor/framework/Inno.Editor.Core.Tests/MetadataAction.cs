using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.action-metadata", "tests/action-metadata")]
public sealed class MetadataAction : EditorAction
{
    public override Type? targetType => typeof(BaseTarget);

    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context) => EditorActionResult.Success();
}
