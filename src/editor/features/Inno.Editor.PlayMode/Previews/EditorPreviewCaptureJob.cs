using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Rendering;
using Inno.Rendering.Runtime;

namespace Inno.Editor.PlayMode;

internal sealed class EditorPreviewCaptureJob(
    string path,
    EditorObjectReference scene,
    CancellationToken cancellationToken
) {
    private const int C_SETTLED_FRAMES = 3;
    private static readonly TimeSpan TIMEOUT = TimeSpan.FromSeconds(60);
    private readonly TaskCompletionSource<EditorActionResult> m_completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource m_readbackCancellation = new();
    private readonly Stopwatch m_clock = Stopwatch.StartNew();
    private Task<EditorViewportReadback>? m_readback;
    private ulong m_outputGeneration;
    private int m_settledFrames;
    private ulong? m_lastObservedFrame;

    internal string path { get; } = path;
    internal Task<EditorActionResult> completion => m_completion.Task;
    internal EditorPreviewCaptureState state { get; private set; } = EditorPreviewCaptureState.Pending;
    internal string? failure { get; private set; }

    internal void Advance(
        EditorRenderingModule renderer,
        EditorViewportOutput? output,
        string? renderFailure
    ) {
        if (state != EditorPreviewCaptureState.Pending)
        {
            return;
        }
        if (cancellationToken.IsCancellationRequested)
        {
            Cancel(EditorActionStatus.Canceled, "The capture request was canceled.");
            return;
        }
        if (renderFailure is not null)
        {
            Cancel(EditorActionStatus.Unavailable, renderFailure);
            return;
        }
        try
        {
            ulong generation = output?.generation ?? 0;
            if (m_readback is null)
            {
                if (m_outputGeneration != generation)
                {
                    m_settledFrames = 0;
                    m_lastObservedFrame = null;
                    m_outputGeneration = generation;
                }
                ulong frame = 0;
                RenderTargetArtifactStatus? readiness = output is EditorViewportOutput submitted
                                                        ? renderer.GetCaptureReadiness(submitted, out frame)
                                                        : null;
                if (readiness is RenderTargetArtifactStatus.Failed or RenderTargetArtifactStatus.Unavailable)
                {
                    Cancel(
                        EditorActionStatus.Unavailable,
                        "The preview output could not render with its required shader or texture artifacts."
                    );
                    return;
                }
                string? waiting = readiness == RenderTargetArtifactStatus.Pending
                                  ? "the preview's shader or texture artifacts"
                                  : output is not { isReady: true } || readiness is null
                                    ? "a rendered frame"
                                    : null;
                if (waiting is not null)
                {
                    m_settledFrames = 0;
                    m_lastObservedFrame = null;
                }
                else if (m_lastObservedFrame != frame)
                {
                    m_settledFrames = frame > 0 && m_lastObservedFrame == frame - 1 ? m_settledFrames + 1 : 1;
                    m_lastObservedFrame = frame;
                }
                if (m_settledFrames < C_SETTLED_FRAMES)
                {
                    CheckTimeout(waiting ?? "the rendered output to settle");
                    return;
                }
                m_readback = renderer.ReadAsync(output!.Value, m_readbackCancellation.Token).AsTask();
            }
            else if (m_outputGeneration != generation)
            {
                Cancel(EditorActionStatus.Unavailable, "The preview output generation changed during capture.");
                return;
            }
            if (!m_readback.IsCompleted)
            {
                CheckTimeout("the GPU readback");
                return;
            }
            EditorViewportReadback readback = m_readback.GetAwaiter().GetResult();
            if (readback.output != output || readback.frameIndex <= m_lastObservedFrame)
            {
                Cancel(EditorActionStatus.Unavailable, "The captured frame is stale or belongs to a different preview output.");
                return;
            }
            RenderTextureReadbackResult result = readback.pixels;
            cancellationToken.ThrowIfCancellationRequested();
            byte[] png = EditorPreviewPng.Encode(result);
            EditorActionResult success = EditorActionResult.SuccessWithArtifact(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["path"] = path,
                    ["mimeType"] = "image/png",
                    ["width"] = result.descriptor.width.ToString(CultureInfo.InvariantCulture),
                    ["height"] = result.descriptor.height.ToString(CultureInfo.InvariantCulture),
                    ["viewportID"] = readback.output.viewportID,
                    ["outputGeneration"] = readback.output.generation.ToString(CultureInfo.InvariantCulture),
                    ["frame"] = readback.frameIndex.ToString(CultureInfo.InvariantCulture)
                },
                new EditorActionArtifact("image/png", png),
                scene
            );
            bool published;
            using (AtomicFilePublication publication = AtomicFile.StageBytes(
                path,
                png,
                cancellationToken: cancellationToken
            )) {
                published = publication.TryCommit(cancellationToken);
            }
            if (!published)
            {
                Cancel(EditorActionStatus.Canceled, "The capture request was canceled before publication.");
                return;
            }
            Complete(success);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Cancel(EditorActionStatus.Canceled, "The capture request was canceled before publication.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException
                                          && RetirementPendingException.Find(exception) is null
        )
        {
            Cancel(EditorActionStatus.Unavailable, exception.Message);
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            Cancel(EditorActionStatus.Failed, exception.Message);
        }
    }

    internal void Cancel(
        EditorActionStatus status,
        string reason
    ) {
        if (state != EditorPreviewCaptureState.Pending)
        {
            return;
        }
        m_readbackCancellation.Cancel();
        Complete(EditorActionResult.Failure(status, reason));
    }

    private void CheckTimeout(string waiting)
    {
        if (m_clock.Elapsed >= TIMEOUT)
        {
            Cancel(
                EditorActionStatus.Unavailable,
                $"The capture timed out after {TIMEOUT.TotalSeconds:0} seconds waiting for {waiting}."
            );
        }
    }

    private void Complete(EditorActionResult result)
    {
        state = result.succeeded ? EditorPreviewCaptureState.Completed : EditorPreviewCaptureState.Failed;
        failure = result.succeeded ? null : result.message;
        m_readbackCancellation.Dispose();
        m_completion.SetResult(result);
    }
}
