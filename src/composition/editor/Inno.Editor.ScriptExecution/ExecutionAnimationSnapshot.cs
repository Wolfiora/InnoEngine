using System;
using System.IO;
using Inno.Animation;
using Inno.Animation.Runtime;
using Inno.Core.Serialization;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scripting.Execution;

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

    /// <inheritdoc/>
    public ReadOnlyMemory<byte>? Inspect(
        RuntimeSession world,
        ReadOnlyMemory<byte> query
    ) {
        try
        {
            AnimationControllerInspection? inspection = world.subsystems.GetRequiredSubsystem<AnimationRuntime>()
                .InspectController(
                    serialization.Deserialize<AnimationControllerQuery>(query.Span),
                    id => Resolve(world, id),
                    id => world.options.contentStore is not null && world.assets.TryLoad(id, out AnimationAsset? asset) ? asset : null
                );
            if (inspection is null)
            {
                return null;
            }
            return serialization.CaptureSnapshot(inspection).ToArray(ScriptExecutionFrame.PROPERTY_BYTES_LIMIT);
        }
        catch (Exception failure) when (failure is InvalidDataException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static AnimationTarget Resolve(
        RuntimeSession world,
        Guid target
    ) => world.scenes.Find<EngineObject>(target) is { isDestroyed: false } destination
         ? new AnimationTarget(destination.identity)
         : default;
}
