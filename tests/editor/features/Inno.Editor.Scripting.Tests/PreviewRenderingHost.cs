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
    public ulong currentFrameIndex => (ulong)submitted.Count;

    /// <inheritdoc/>
    public RenderFrameStatistics? frameStatistics => null;

    /// <inheritdoc/>
    public string? defaultPipelineTypeID => null;

    public RenderTargetArtifactStatus readiness { get; set; } = RenderTargetArtifactStatus.Ready;
    public ulong readbackFrame { get; set; } = 42;
    public TaskCompletionSource? holdReadback { get; set; }
    public CancellationToken readbackCancellation { get; private set; }
    public WeakReference? lastReadback { get; private set; }

    public IReadOnlyList<ViewContentItem> Collect(ViewContentContext context) => [];

    public RenderTargetArtifactStatus? GetCaptureReadiness(
        EditorViewportOutput output,
        out ulong frameIndex
    ) {
        frameIndex = currentFrameIndex;
        return submitted.Contains(output.viewportID) && !released.Contains(output.viewportID) ? readiness : null;
    }

    public EditorViewportOutput Submit(EditorViewportComposition composition)
    {
        submitted.Add(composition.viewportID);
        return new EditorViewportOutput(composition.viewportID, 1, composition.pixelWidth, composition.pixelHeight, true);
    }

    public bool TryGetPreview(
        EditorViewportOutput output,
        out EditorPreviewHandle handle
    ) {
        handle = new EditorPreviewHandle(1, 1, output.pixelWidth, output.pixelHeight);
        return submitted.Contains(output.viewportID) && !released.Contains(output.viewportID);
    }

    public async ValueTask<EditorViewportReadback> ReadAsync(
        EditorViewportOutput output,
        CancellationToken cancellationToken
    ) {
        if (!submitted.Contains(output.viewportID) || released.Contains(output.viewportID))
        {
            throw new InvalidOperationException($"Editor viewport '{output.viewportID}' has no completed render texture to read.");
        }
        readbackCancellation = cancellationToken;
        if (holdReadback is TaskCompletionSource barrier)
        {
            await barrier.Task.ConfigureAwait(false);
        }
        var descriptor = new RenderTextureDescriptor(
            output.pixelWidth,
            output.pixelHeight,
            RenderTextureFormat.RGBA8,
            RenderTextureUsage.ColorAttachment | RenderTextureUsage.Readback
        );
        var pixels = new byte[output.pixelWidth * output.pixelHeight * 4];
        Array.Fill(pixels, (byte)0x7F);
        var result = new RenderTextureReadbackResult(descriptor, 0, output.pixelWidth * 4, pixels);
        lastReadback = new WeakReference(result);
        return new EditorViewportReadback(output, readbackFrame, result);
    }

    public void Draw(
        EditorViewportOutput output,
        Vector2 logicalSize
    ) {}

    public void Release(string viewportID) => released.Add(viewportID);

    public void ReleaseAll() {}

    internal int editBuilds { get; set; }
    internal Dictionary<string, string> sceneNames { get; } = [];
}
