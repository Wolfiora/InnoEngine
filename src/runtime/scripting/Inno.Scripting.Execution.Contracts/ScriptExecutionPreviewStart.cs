using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Execution;

/// <summary>
/// Carries one detached preview scene and its optional generation-local initialization request.
/// </summary>
public sealed class ScriptExecutionPreviewStart
{
    private const int ID_SIZE = 16;
    private const int HEADER_SIZE = ID_SIZE + sizeof(int);

    /// <summary>
    /// Validates the entire request before the worker receives an open command.
    /// </summary>
    /// <param name="scene">
    /// One authored scene with an optional seed.
    /// </param>
    /// <param name="initializer">
    /// Stable initializer type identity, or empty to use the scene as authored.
    /// </param>
    /// <param name="initialState">
    /// Initializer bytes borrowed until the open exchange completes.
    /// </param>
    public ScriptExecutionPreviewStart(
        ScriptExecutionSceneSet scene,
        Guid initializer = default,
        ReadOnlyMemory<byte> initialState = default
    ) {
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.scenes.Count != 1 || scene.scenes[0].IsEmpty
            || scene.scenes[0].Length > ScriptExecutionSceneSet.SCENE_BYTES_LIMIT
            || scene.activeSceneID == Guid.Empty || !scene.simulationState.IsEmpty || scene.outputSize.HasValue
            || !scene.animationState.IsEmpty || !scene.inputState.IsEmpty
        ) {
            throw new ArgumentException("A preview requires one bounded initial scene.", nameof(scene));
        }
        ArgumentOutOfRangeException.ThrowIfGreaterThan(initialState.Length, ScriptExecutionChannel.FRAME_LIMIT);
        if (initializer == Guid.Empty && !initialState.IsEmpty)
        {
            throw new ArgumentException("Initial state requires an explicit initializer.", nameof(initializer));
        }
        this.scene = scene;
        this.initializer = initializer;
        this.initialState = initialState;
    }

    /// <summary>
    /// Gets the initial scene in its original identity domain.
    /// </summary>
    public ScriptExecutionSceneSet scene { get; }

    /// <summary>
    /// Gets the stable type identity to resolve in the receiving generation.
    /// </summary>
    public Guid initializer { get; }

    /// <summary>
    /// Gets the opaque initializer payload.
    /// </summary>
    public ReadOnlyMemory<byte> initialState { get; }

    internal async ValueTask WriteAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        var header = new byte[HEADER_SIZE];
        initializer.TryWriteBytes(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(ID_SIZE), initialState.Length);
        await channel.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        if (!initialState.IsEmpty)
        {
            await channel.WriteAsync(initialState, cancellationToken).ConfigureAwait(false);
        }
        await scene.WriteAsync(channel, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads a preview initialization request on the worker.
    /// </summary>
    public sealed class Receiver
    {
        /// <summary>
        /// Reads the payload following an open command, checking the header before allocating state.
        /// </summary>
        /// <param name="channel">
        /// The authenticated worker channel.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the exchange.
        /// </param>
        /// <returns>
        /// The detached preview request.
        /// </returns>
        public async ValueTask<ScriptExecutionPreviewStart> ReceiveAsync(
            ScriptExecutionChannel channel,
            CancellationToken cancellationToken
        ) {
            ArgumentNullException.ThrowIfNull(channel);
            var header = new byte[HEADER_SIZE];
            await channel.ReadFrameIntoAsync(header, cancellationToken).ConfigureAwait(false);
            var initializer = new Guid(header.AsSpan(0, ID_SIZE));
            int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(ID_SIZE));
            if (length is < 0 or > ScriptExecutionChannel.FRAME_LIMIT || initializer == Guid.Empty && length != 0)
            {
                throw new InvalidDataException("Invalid preview initializer payload.");
            }
            var state = new byte[length];
            if (length != 0)
            {
                await channel.ReadFrameIntoAsync(state, cancellationToken).ConfigureAwait(false);
            }
            ScriptExecutionSceneSet scene = await new ScriptExecutionSceneSet.Receiver().ReceiveAsync(channel, null, cancellationToken)
                .ConfigureAwait(false) ?? throw new EndOfStreamException("The Editor closed during preview initialization.");
            return new ScriptExecutionPreviewStart(scene, initializer, state);
        }
    }
}
