using System;
using System.Collections.Generic;

namespace Inno.Scripting.Execution;

/// <summary>
/// Describes the published worker's world at a simulation frame boundary.
/// </summary>
/// <param name="frameCount">
/// The number of simulation frames completed, including frames continued from a checkpoint.
/// </param>
/// <param name="randomSeed">
/// The seed of the world's current random stream.
/// </param>
/// <param name="isPaused">
/// Whether the execution clock is stopped or the runtime has paused scaled simulation.
/// </param>
/// <param name="activeSceneID">
/// The persistent identity of the active scene, if there is one.
/// </param>
/// <param name="sceneIDs">
/// The persistent identities of all loaded scenes in load order.
/// </param>
public sealed record ScriptExecutionWorldState(
    long frameCount,
    int randomSeed,
    bool isPaused,
    Guid? activeSceneID,
    IReadOnlyList<Guid> sceneIDs
);
