using System;

namespace Inno.Editor.Avalonia;

internal sealed record AnimationInspectionTarget(
    Guid document,
    AnimationEditorMode mode,
    Guid item,
    Guid edge = default,
    string? track = null,
    int frame = 0
);

internal enum AnimationEditorMode
{
    Timeline,
    StateMachine,
    BlendTree
}
