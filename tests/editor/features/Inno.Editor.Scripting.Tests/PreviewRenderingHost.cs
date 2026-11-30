using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Rendering;
using Inno.Rendering;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Scripting.Tests;

public sealed class PreviewRenderingHost : IEditorRenderingHost, IViewContentCollector
{
    public List<string> released { get; } = [];
    public List<string> submitted { get; } = [];
    public IViewContentCollector viewContent => this;
    public ulong currentFrameIndex => 0;

    public int pendingTargetArtifacts { get; set; }

    public IReadOnlyList<ViewContentItem> Collect(ViewContentContext context) => [];

    public EditorViewportOutput Submit(EditorViewportComposition composition)
    {
        submitted.Add(composition.viewportID);
        return new EditorViewportOutput(composition.viewportID, default, composition.pixelWidth, composition.pixelHeight);
    }

    public bool TryGetPreview(
        EditorViewportOutput output,
        out EditorPreviewHandle handle
    ) {
        handle = new EditorPreviewHandle(1, 1, output.pixelWidth, output.pixelHeight);
        return submitted.Contains(output.viewportID) && !released.Contains(output.viewportID);
    }

    public ValueTask<RenderTextureReadbackResult> ReadAsync(
        EditorViewportOutput output,
        CancellationToken cancellationToken
    ) {
        if (!submitted.Contains(output.viewportID) || released.Contains(output.viewportID))
        {
            throw new InvalidOperationException($"Editor viewport '{output.viewportID}' has no completed render texture to read.");
        }
        var descriptor = new RenderTextureDescriptor(
            output.pixelWidth,
            output.pixelHeight,
            RenderTextureFormat.RGBA8,
            RenderTextureUsage.ColorAttachment | RenderTextureUsage.Readback
        );
        var pixels = new byte[output.pixelWidth * output.pixelHeight * 4];
        Array.Fill(pixels, (byte)0x7F);
        return ValueTask.FromResult(new RenderTextureReadbackResult(descriptor, 0, output.pixelWidth * 4, pixels));
    }

    public void Draw(
        EditorViewportOutput output,
        Vector2 logicalSize
    ) {}

    public void Release(string viewportID) => released.Add(viewportID);

    public void ReleaseAll() {}
}
