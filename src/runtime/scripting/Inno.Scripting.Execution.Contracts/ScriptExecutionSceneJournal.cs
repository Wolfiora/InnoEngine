using System;
using System.Collections.Generic;
using System.IO;

namespace Inno.Scripting.Execution;

/// <summary>
/// Tracks one immutable checkpoint for an ordered, single-direction stream on one worker connection.
/// Keep separate journals for capture and candidate restoration. Drop the journal with its stream.
/// </summary>
public sealed class ScriptExecutionSceneJournal
{
    private const int BLOCK_SIZE = 4096;

    private IReadOnlyList<ReadOnlyMemory<byte>> m_scenes = [];

    internal Guid revision { get; private set; }

    internal void Commit(
        Guid revision,
        IReadOnlyList<ReadOnlyMemory<byte>> scenes
    ) {
        this.revision = revision;
        m_scenes = scenes;
    }

    internal void MarkChanges(
        int index,
        ReadOnlySpan<byte> scene,
        Span<byte> mask
    ) {
        ReadOnlySpan<byte> previous = GetScene(index).Span;
        for (int offset = 0; offset < scene.Length; offset += BLOCK_SIZE)
        {
            int length = Math.Min(BLOCK_SIZE, scene.Length - offset);
            if (offset + length > previous.Length || !scene.Slice(offset, length).SequenceEqual(previous.Slice(offset, length)))
            {
                int block = offset / BLOCK_SIZE;
                mask[block / 8] |= (byte)(1 << (block % 8));
            }
        }
    }

    internal ReadOnlyMemory<byte> ValidateMask(
        int index,
        int length,
        ReadOnlySpan<byte> mask
    ) {
        ReadOnlyMemory<byte> previous = GetScene(index);
        int blocks = (length + BLOCK_SIZE - 1) / BLOCK_SIZE;
        for (int block = 0; block < mask.Length * 8; block++)
        {
            bool changed = (mask[block / 8] & (1 << (block % 8))) != 0;
            int end = Math.Min((block + 1) * BLOCK_SIZE, length);
            if (block >= blocks && changed || block < blocks && !changed && end > previous.Length)
            {
                throw new InvalidDataException("A checkpoint refers to an unavailable scene block.");
            }
        }
        return previous;
    }

    internal static int MaskSize(int length) => (length + BLOCK_SIZE * 8 - 1) / (BLOCK_SIZE * 8);

    internal static IEnumerable<(int offset, int length)> ChangedRanges(
        ReadOnlyMemory<byte> mask,
        int length
    ) {
        int start = 0;
        for (int offset = 0; offset < length; offset += BLOCK_SIZE)
        {
            int block = offset / BLOCK_SIZE;
            if ((mask.Span[block / 8] & (1 << (block % 8))) != 0)
            {
                continue;
            }
            if (offset > start)
            {
                yield return (start, offset - start);
            }
            start = offset + BLOCK_SIZE;
        }
        if (length > start)
        {
            yield return (start, length - start);
        }
    }

    private ReadOnlyMemory<byte> GetScene(int index) => index < m_scenes.Count ? m_scenes[index] : default;
}
