using System;
using System.Collections.Generic;
using Inno.Core.Mathematics;
using Inno.Editor.Interactions;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Rendering;

/// <summary>
/// Returns one rendering-model contribution without exposing a GPU backend.
/// </summary>
public sealed class EditorViewportContribution
{
    /// <summary>
    /// Creates a viewport model contribution.
    /// </summary>
    /// <param name="data">
    /// Pipeline-defined frame-only data.
    /// </param>
    /// <param name="pipeline">
    /// Contributor-selected pipeline, or null for the project default.
    /// </param>
    /// <param name="targetFormat">
    /// Presentation target format expected by the pipeline.
    /// </param>
    /// <param name="manipulationSpace">
    /// Optional exact view/projection contract for host-owned transform manipulation tools.
    /// </param>
    public EditorViewportContribution(
        RenderFrameData data,
        RenderPipelineAsset? pipeline = null,
        RenderTextureFormat targetFormat = RenderTextureFormat.RGBA8Srgb,
        EditorViewportManipulationSpace? manipulationSpace = null
    ) {
        ArgumentNullException.ThrowIfNull(data);
        this.data = data;
        this.pipeline = pipeline;
        this.targetFormat = targetFormat;
        this.manipulationSpace = manipulationSpace;
    }

    /// <summary>
    /// Gets pipeline-defined frame-only data.
    /// </summary>
    public RenderFrameData data { get; }

    /// <summary>
    /// Gets the selected pipeline, or null for the project default.
    /// </summary>
    public RenderPipelineAsset? pipeline { get; }

    /// <summary>
    /// Gets the presentation target format expected by the pipeline.
    /// </summary>
    public RenderTextureFormat targetFormat { get; }

    /// <summary>
    /// Gets the optional exact view/projection contract used by host-owned transform manipulation tools.
    /// </summary>
    public EditorViewportManipulationSpace? manipulationSpace { get; }

    /// <summary>
    /// Gets the Scene hit regions projected by this frame's camera in back-to-front order.
    /// Omit when picking is unavailable. An empty list represents a selectable empty image.
    /// </summary>
    public IReadOnlyList<EditorViewportPickRegion>? pickRegions { get; init; }
}

/// <summary>
/// Describes a selectable rectangle in normalized Scene image coordinates.
/// </summary>
/// <param name="owner">
/// The exact object drawn in this image.
/// </param>
/// <param name="left">
/// Inclusive left edge.
/// </param>
/// <param name="top">
/// Inclusive top edge.
/// </param>
/// <param name="right">
/// Exclusive right edge.
/// </param>
/// <param name="bottom">
/// Exclusive bottom edge.
/// </param>
public readonly record struct EditorViewportPickRegion(
    EditorObjectReference owner,
    float left,
    float top,
    float right,
    float bottom
) {
    /// <summary>
    /// Gets the owner's local position used to draw this translation handle.
    /// </summary>
    public Vector3 origin { get; init; }

    /// <summary>
    /// Gets the local translation per image width to the right for the sampled camera.
    /// Leave both axes zero for a selection-only region.
    /// </summary>
    public Vector3 horizontal { get; init; }

    /// <summary>
    /// Gets the local translation per image height downwards for the sampled camera.
    /// </summary>
    public Vector3 vertical { get; init; }
}
