using System;
using Inno.Core.Mathematics;
using Inno.Extensibility.Types;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Maps local surface coordinates back to a visible output point for UI inspection.
/// </summary>
[StableTypeID("83c41e21-f8e2-42af-a7c2-4b996f860b98")]
public interface IProjectedPointerTarget : IViewPointerTarget
{
    /// <summary>
    /// Binds the current view and its hit test until the next view or retirement.
    /// </summary>
    /// <param name="view">
    /// The view through which this surface is visible.
    /// </param>
    /// <param name="receivesPointer">
    /// Reports whether a point belongs to this surface after visibility and occlusion checks.
    /// </param>
    void BindProjection(
        RenderView view,
        Func<Vector2, bool> receivesPointer
    );
}
