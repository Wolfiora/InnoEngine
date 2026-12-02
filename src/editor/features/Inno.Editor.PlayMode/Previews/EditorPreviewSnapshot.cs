using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Describes one currently owned preview without retaining runtime or plugin instances.
/// </summary>
/// <param name="id">
/// The preview identity, valid only in its workspace and lifetime.
/// </param>
/// <param name="clientID">
/// The action client authorized to change or stop this preview.
/// </param>
/// <param name="source">
/// The editing scene from which the copy was created.
/// </param>
/// <param name="scene">
/// The isolated runtime scene, addressed in its own identity domain.
/// </param>
/// <param name="paused">
/// Whether only explicit step actions advance simulation.
/// </param>
/// <param name="retiring">
/// Whether dispatch has stopped while owned work and resources finish retiring.
/// </param>
/// <param name="name">
/// The current name of the isolated scene, copied for presentation and automation.
/// </param>
/// <param name="failure">
/// A neutral failure explanation, or null while healthy.
/// </param>
/// <param name="renderFailure">
/// The latest output failure, separate from simulation health.
/// </param>
/// <param name="outputReady">
/// Whether the latest output has a completed presentation texture.
/// </param>
/// <param name="captureState">
/// The state of the latest PNG capture requested for this preview.
/// </param>
/// <param name="capturePath">
/// The absolute PNG destination of the latest capture, or null before any capture.
/// </param>
/// <param name="captureFailure">
/// The latest capture failure, or null unless the capture failed.
/// </param>
/// <param name="randomSeed">
/// The seed of the preview session's random stream; pass it to preview/start to reproduce the run.
/// </param>
/// <param name="outputGeneration">
/// The current renderer-owned output generation, or zero while the output is unavailable.
/// </param>
public sealed record EditorPreviewSnapshot(
    Guid id,
    Guid clientID,
    EditorObjectReference source,
    EditorObjectReference scene,
    bool paused,
    bool retiring,
    string name,
    string? failure,
    string? renderFailure,
    bool outputReady,
    EditorPreviewCaptureState captureState,
    string? capturePath,
    string? captureFailure,
    int randomSeed,
    ulong outputGeneration
);
