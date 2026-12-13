using System;
using Inno.Animation;
using Inno.Animation.Runtime;
using Inno.Core.Serialization;
using Inno.Runtime;
using Inno.Scene;

namespace Inno.Editor.ScriptExecution;

/// <summary>
/// Couples each worker checkpoint to its world's live scene identities and Animation subsystem.
/// </summary>
internal sealed class ExecutionAnimationSnapshot(SerializationRegistry serialization) : IExecutionAnimationSnapshot
{
    /// <inheritdoc/>
    public ReadOnlyMemory<byte> Capture(
        RuntimeSession world,
        int byteLimit
    ) => world.subsystems.GetRequiredSubsystem<AnimationRuntime>()
        .CapturePlayback(serialization, id => Resolve(world, id), byteLimit);

    /// <inheritdoc/>
    public void Restore(
        RuntimeSession world,
        ReadOnlyMemory<byte> snapshot
    ) => world.subsystems.GetRequiredSubsystem<AnimationRuntime>()
        .RestorePlayback(serialization, id => Resolve(world, id), snapshot);

    private static AnimationTarget Resolve(
        RuntimeSession world,
        Guid target
    ) => world.scenes.Find<EngineObject>(target) is { isDestroyed: false } destination
         ? new AnimationTarget(destination.identity)
         : default;
}
