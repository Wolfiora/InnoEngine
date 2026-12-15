using System;
using Inno.Rendering;

namespace Inno.Adapter.Presentation;

/// <summary>
/// Owns an execution output's drawable and the handoff after rendering, on the worker thread.
/// </summary>
/// <param name="prepare">
/// Prepares the output for the requested pixel extent before submitting a frame.
/// </param>
/// <param name="complete">
/// Returns publication status and the exact stamp sent with a composed image.
/// Native windows return zero for both stamp fields.
/// </param>
/// <param name="acquire">
/// Acquires a writable destination for this frame, or an invalid handle when capacity is exhausted.
/// Null selects the device's primary surface.
/// </param>
/// <param name="retire">
/// Releases the output before device disposal.
/// </param>
public sealed record ExecutionPresentationOutput(
    Action<int, int> prepare,
    Func<(bool published, ulong resourceEpoch, ulong sequence)> complete,
    Func<PersistentTextureHandle>? acquire,
    Action retire
);
