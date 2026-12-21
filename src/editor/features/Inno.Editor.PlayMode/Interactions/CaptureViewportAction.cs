using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Rendering;
using Inno.Scripting.Execution;

namespace Inno.Editor.PlayMode;

[EditorAction(
    "rendering/capture-viewport",
    description = "Captures a resident Game or Scene output to an absolute PNG path without advancing simulation."
)]
internal sealed class CaptureViewportAction(
    EditorRenderingModule rendering,
    EditorPlayModeModule play
) : EditorArgumentAction<ViewportCapture>
{
    private int m_capturing;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<ViewportCapture> context)
    {
        ViewportCapture request = context.argument;
        if (!Path.IsPathFullyQualified(request.path)
            || !string.Equals(Path.GetExtension(request.path), ".png", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(request.viewportID)
        ) {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Specify a viewport ID and an absolute PNG path.");
        }
        if (Interlocked.Exchange(ref m_capturing, 1) != 0)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "Another viewport capture is in progress.");
        }
        return EditorActionResult.Pending(RunAsync());

        async Task<EditorActionResult> RunAsync()
        {
            try
            {
                return await CaptureAsync(request.viewportID, request.path, context.cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref m_capturing, 0);
            }
        }
    }

    private async Task<EditorActionResult> CaptureAsync(
        string viewportID,
        string path,
        CancellationToken cancellationToken
    ) {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        RenderTextureReadbackResult pixels;
        string frame;
        string generation;
        if (play.isPlaying && viewportID is ScriptExecutionViewports.GAME or ScriptExecutionViewports.SCENE)
        {
            bool scene = viewportID == ScriptExecutionViewports.SCENE;
            if (play.world is not { } world
                || await world.CaptureViewportAsync(scene, timeout.Token).ConfigureAwait(false) is not { } image
            ) {
                return EditorActionResult.Failure(EditorActionStatus.Unavailable, "No readable Play output is available.");
            }
            var descriptor = new RenderTextureDescriptor(
                image.width,
                image.height,
                RenderTextureFormat.RGBA8Srgb,
                RenderTextureUsage.Readback | RenderTextureUsage.CopyDestination
            );
            pixels = new RenderTextureReadbackResult(descriptor, 0, image.width * 4, image.pixels.Span);
            frame = image.frameNumber.ToString(CultureInfo.InvariantCulture);
            generation = image.identity.generation.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            if (rendering.GetOutput(viewportID) is not { } output
                || (long)output.pixelWidth * output.pixelHeight > ScriptExecutionRenderedFrame.PIXEL_BYTES_LIMIT / 4
            ) {
                return EditorActionResult.Failure(EditorActionStatus.Unavailable, "No readable editor output is available.");
            }
            EditorViewportReadback readback = await rendering.ReadAsync(output, timeout.Token).ConfigureAwait(false);
            if (readback.output != output)
            {
                return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The viewport changed during capture.");
            }
            pixels = readback.pixels;
            frame = readback.frameIndex.ToString(CultureInfo.InvariantCulture);
            generation = output.generation.ToString(CultureInfo.InvariantCulture);
        }

        timeout.Token.ThrowIfCancellationRequested();
        byte[] png = new EditorPreviewPng().Encode(pixels);
        new AtomicFile().WriteAllBytes(path, png, overwrite: true, cancellationToken: timeout.Token);
        return EditorActionResult.SuccessWithArtifact(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["path"] = path,
                ["mimeType"] = "image/png",
                ["width"] = pixels.descriptor.width.ToString(CultureInfo.InvariantCulture),
                ["height"] = pixels.descriptor.height.ToString(CultureInfo.InvariantCulture),
                ["viewportID"] = viewportID,
                ["generation"] = generation,
                ["frame"] = frame
            },
            EditorActionArtifact.FromOwnedBytes("image/png", png)
        );
    }
}
