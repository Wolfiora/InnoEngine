using System;
using System.Buffers.Binary;
using System.IO;

namespace Inno.Scripting.Execution;

/// <summary>
/// Describes the two independent outputs of a single interactive Play world.
/// </summary>
/// <param name="game">
/// Game output size in physical pixels, or null when no Game output is requested or ready.
/// </param>
/// <param name="scene">
/// Scene output size in physical pixels, or null when no Scene output is requested or ready.
/// </param>
public readonly record struct ScriptExecutionViewports(
    (int width, int height)? game,
    (int width, int height)? scene
) {
    /// <summary>
    /// Identifies the Game viewport within a Play session.
    /// </summary>
    public const string GAME = "game-view";

    /// <summary>
    /// Identifies the Scene viewport within a Play session.
    /// </summary>
    public const string SCENE = "scene-view";

    internal const int SIZE = 4 * sizeof(int);

    internal bool isValid => Valid(game) && Valid(scene);

    internal void Write(Span<byte> bytes)
    {
        WriteExtent(bytes, game);
        WriteExtent(bytes[(2 * sizeof(int))..], scene);
    }

    internal static ScriptExecutionViewports Read(ReadOnlySpan<byte> bytes)
        => new(ReadExtent(bytes), ReadExtent(bytes[(2 * sizeof(int))..]));

    private static bool Valid((int width, int height)? extent)
        => extent is not { } size || ScriptExecutionRenderedFrame.GetPixelSize(size.width, size.height) != 0;

    private static (int width, int height)? ReadExtent(ReadOnlySpan<byte> bytes)
    {
        int width = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        int height = BinaryPrimitives.ReadInt32LittleEndian(bytes[sizeof(int)..]);
        if (width == 0 && height == 0)
        {
            return null;
        }
        if (!Valid((width, height)))
        {
            throw new InvalidDataException("Invalid execution viewport extent.");
        }
        return (width, height);
    }

    private static void WriteExtent(
        Span<byte> bytes,
        (int width, int height)? extent
    ) {
        (int width, int height) size = extent.GetValueOrDefault();
        BinaryPrimitives.WriteInt32LittleEndian(bytes, size.width);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[sizeof(int)..], size.height);
    }
}
