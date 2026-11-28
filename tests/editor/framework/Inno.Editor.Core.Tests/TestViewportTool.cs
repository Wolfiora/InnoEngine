using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

public sealed class TestViewportTool : EditorViewportTool
{
    public int downCount { get; private set; }
    public int upCount { get; private set; }
    public override string id => "tests.viewport.paint";
    public override EditorViewportCursor cursor => EditorViewportCursor.Crosshair;

    public override void OnPointerDown(
        EditorViewportToolContext context,
        EditorViewportPointerEvent pointer
    ) {
        downCount++;
        context.CapturePointer(pointer.pointerID);
        context.BeginHistoryGesture("Paint Tile");
        _ = context.Execute(new EditorActionRequest("tests/owned-history"));
    }

    public override void OnPointerUp(
        EditorViewportToolContext context,
        EditorViewportPointerEvent pointer
    ) {
        upCount++;
        context.CompleteHistoryGesture(commit: true);
        context.ReleasePointer();
    }
}
