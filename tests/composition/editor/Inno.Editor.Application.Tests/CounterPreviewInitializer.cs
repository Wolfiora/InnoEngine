using System;
using System.Linq;
using Inno.Editor.PlayMode;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

[StableTypeID("f08f734d-3182-456e-bce0-e45f60211049")]
public sealed class CounterPreviewInitializer : EditorPreviewInitializer
{
    protected override void Initialize(
        GameScene scene,
        ReadOnlyMemory<byte> initialState
    ) {
        int count = initialState.Span[0];
        scene.GetSystems().OfType<PreviewCounterSystem>().Single().count = count;
        scene.name = "Preview " + count;
        if (count == 255)
        {
            throw new InvalidOperationException("Rejected initial state.");
        }
    }
}
