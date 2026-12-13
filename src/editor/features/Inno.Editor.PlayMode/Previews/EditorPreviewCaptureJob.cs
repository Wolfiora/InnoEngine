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
    EditorPreviewPng encoder,
    CancellationToken cancellationToken
) : IDisposable
{
    private const int SETTLED_FRAMES = 3;
    private static readonly TimeSpan TIMEOUT = TimeSpan.FromSeconds(60);

    private readonly AtomicFile m_atomicFile = new();
    private readonly TaskCompletionSource<EditorActionResult> m_completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource m_readbackCancellation = new();
    private readonly Stopwatch m_clock = Stopwatch.StartNew();
    private Task<EditorViewportReadback>? m_readback;
    private AtomicFilePublication? m_publication;
    private ulong m_outputGeneration;
    private int m_settledFrames;
    private ulong? m_lastObservedFrame;
    private bool m_disposed;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_disposed) return;

        if (state == EditorPreviewCaptureState.Pending)
        {
            Cancel(EditorActionStatus.Canceled, "The preview capture was disposed before completion.");
        }
        if (m_readback is { IsCompleted: false })
        {
            throw new RetirementPendingException("The preview capture still owns an active GPU readback.");
        }

        if (m_readback is { IsFaulted: true } readback)
        {
            failure = readback.Exception?.GetBaseException().Message;
        }
        m_readback = null;

        Exception? cleanupFailure = RetirePublication();
        if (cleanupFailure is not null)
        {
            throw new RetirementPendingException(
                "The preview capture still owns a staged candidate that could not be deleted.",
                cleanupFailure
            );
        }

        m_readbackCancellation.Dispose();
        m_disposed = true;
    }

    internal string path { get; } = path;
    internal Task<EditorActionResult> completion => m_completion.Task;
    internal EditorPreviewCaptureState state { get; private set; } = EditorPreviewCaptureState.Pending;
    internal string? failure { get; private set; }

    internal bool canRetire => state != EditorPreviewCaptureState.Pending && m_readback is not { IsCompleted: false };

    internal void Advance(
        EditorRenderingModule renderer,
        EditorViewportOutput? output,
        string? renderFailure
    ) {
        if (m_publication is not null && !TryRetirePublication())
        {
            return;
        }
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
        EditorActionArtifact? unpublishedArtifact = null;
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
                if (m_settledFrames < SETTLED_FRAMES)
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
            m_readback = null;
            if (readback.output != output || readback.frameIndex <= m_lastObservedFrame)
            {
                Cancel(EditorActionStatus.Unavailable, "The captured frame is stale or belongs to a different preview output.");
                return;
            }
            RenderTextureReadbackResult result = readback.pixels;
            cancellationToken.ThrowIfCancellationRequested();
            byte[] png = encoder.Encode(result);
            unpublishedArtifact = EditorActionArtifact.FromOwnedBytes("image/png", png);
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
                unpublishedArtifact,
                scene
            );
            m_publication = m_atomicFile.StageBytes(path, png, cancellationToken: cancellationToken);
            bool published;
            try
            {
                published = m_publication.TryCommit(cancellationToken);
            }
            catch (Exception publicationFailure)
            {
                Exception? cleanupFailure = RetirePublication();
                if (cleanupFailure is not null)
                {
                    throw new AggregateException(publicationFailure, cleanupFailure);
                }
                throw;
            }
            if (!published)
            {
                Exception? cleanupFailure = RetirePublication();
                string message = "The capture request was canceled before publication.";
                if (cleanupFailure is not null)
                {
                    message += " The staged candidate remains owned for retirement retry.";
                }
                Cancel(EditorActionStatus.Canceled, message);
                return;
            }
            m_publication = null;
            Complete(success);
            unpublishedArtifact = null;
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
        finally
        {
            unpublishedArtifact?.DiscardBufferedBytes();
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

    private bool TryRetirePublication()
    {
        Exception? failure = RetirePublication();
        if (failure is null)
        {
            return true;
        }
        if (state == EditorPreviewCaptureState.Pending)
        {
            Cancel(EditorActionStatus.Failed, failure.Message);
        }
        return false;
    }

    private Exception? RetirePublication()
    {
        if (m_publication is null)
        {
            return null;
        }
        try
        {
            m_publication.Dispose();
            m_publication = null;
            return null;
        }
        catch (Exception failure)
        {
            return failure;
        }
    }

    private void Complete(EditorActionResult result)
    {
        state = result.succeeded ? EditorPreviewCaptureState.Completed : EditorPreviewCaptureState.Failed;
        failure = result.succeeded ? null : result.message;
        m_completion.SetResult(result);
    }
}
