using Xunit;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Input;

namespace Inno.Rendering.Runtime.Tests;

public sealed class RenderOutputInputTests
{
    [Fact]
    public void ViewportUsesTheSameOrderedCompositionFrameAndSuspensionHidesIt()
    {
        var frame = new InputSnapshot(
            7,
            keysPressed: [KeyCode.A],
            textInput: ["你"],
            changes: [new InputChange(InputChangeKind.TextCommitted, text: "你")],
            composition: new TextComposition("hao")
        );
        var output = new RenderOutputInput(new Vector2(12, 13), true, frame);
        Assert.Same(frame, output.snapshot);
        Assert.Equal("hao", output.snapshot.composition!.text);
        Assert.Equal(InputChangeKind.TextCommitted, Assert.Single(output.snapshot.changes).kind);
        Assert.Equal(12, output.pointerPosition.x);
        var blocked = new RenderOutputInput(default, true, frame, interactionEnabled: false);
        Assert.False(blocked.pointerInside);
        Assert.Empty(blocked.textInput);
        Assert.Null(blocked.snapshot.composition);
        Assert.Empty(blocked.snapshot.changes);
    }
}
