using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Inno.Core.Serialization;

namespace Inno.Runtime;

/// <summary>
/// Holds immutable scene values in load order without retaining a live session or script generation.
/// </summary>
public sealed class RuntimeSceneSnapshot
{
    private readonly SerializationSnapshot[] m_scenes;

    internal RuntimeSceneSnapshot(
        Guid? activeSceneID,
        SerializationSnapshot[] scenes
    ) {
        this.activeSceneID = activeSceneID;
        m_scenes = scenes;
    }

    /// <summary>
    /// Gets the active scene's persistent identity at the capture boundary.
    /// </summary>
    public Guid? activeSceneID { get; }

    /// <summary>
    /// Encodes all scenes in deterministic order. May run on a background worker.
    /// </summary>
    /// <param name="maximumBytes">
    /// Maximum combined payload length.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels between scenes.
    /// </param>
    /// <returns>
    /// Detached caller-owned payloads.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The encoded scene set exceeds the supplied budget.
    /// </exception>
    public IReadOnlyList<ReadOnlyMemory<byte>> Encode(
        int maximumBytes,
        CancellationToken cancellationToken = default
    ) {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        var payloads = new ReadOnlyMemory<byte>[m_scenes.Length];
        int remaining = maximumBytes;
        for (int index = 0; index < m_scenes.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                payloads[index] = m_scenes[index].ToArray(remaining);
            }
            catch (InvalidDataException exception)
            {
                throw new InvalidDataException(
                    $"Cannot encode scene {index + 1} with {remaining} of {maximumBytes} checkpoint bytes remaining.",
                    exception
                );
            }
            remaining -= payloads[index].Length;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return payloads;
    }
}
