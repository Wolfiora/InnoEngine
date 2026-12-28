using System;
using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Describes the Play Mode state observed by automation clients.
/// </summary>
/// <param name="state">
/// The current transition state.
/// </param>
/// <param name="paused">
/// Whether the playing session holds its frames.
/// </param>
/// <param name="frameCount">
/// The number of frames simulated by the active session.
/// </param>
/// <param name="failure">
/// The most recent transition or simulation failure, or <see langword="null"/>.
/// </param>
/// <param name="randomSeed">
/// The seed of the active session's random stream, or <see langword="null"/> without a session.
/// </param>
/// <param name="scenes">
/// Exact references of the loaded Play scenes; pass them to scene queries and runtime actions.
/// </param>
/// <param name="outputGeneration">
/// The current renderer-owned Game View output generation, or zero while unavailable.
/// </param>
public sealed record EditorPlayModeSnapshot(
    EditorPlayModeState state,
    bool paused,
    long frameCount,
    string? failure,
    int? randomSeed,
    IReadOnlyList<EditorObjectReference> scenes,
    ulong outputGeneration
) {
    /// <summary>
    /// Identifies the current Play worker for session-scoped queries, or empty outside Play.
    /// </summary>
    public Guid sessionID { get; init; }

    /// <summary>
    /// Gets why the presentation owner cannot produce the Game View output, or <see langword="null"/> while an output
    /// is resident or still pending.
    /// </summary>
    public string? outputUnavailableReason { get; init; }

    /// <summary>
    /// Gets the completed worker frame observed by this query. A paused receipt remains stable until a step or resume.
    /// </summary>
    public long acknowledgedFrame => frameCount;
}
