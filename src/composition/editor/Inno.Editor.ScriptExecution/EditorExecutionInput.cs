using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Input;
using Inno.Scripting.Execution;

namespace Inno.Editor.ScriptExecution;

/// <summary>
/// Encodes Editor keyboard, pointer and text input for one simulation frame.
/// </summary>
public sealed class EditorExecutionInput
{
    private const int ITEM_LIMIT = 1024;
    private const KeyModifier MODIFIER_MASK = KeyModifier.Alt | KeyModifier.Control | KeyModifier.Shift | KeyModifier.Super;
    private static readonly KeyCode[] KEYS = Enum.GetValues<KeyCode>();
    private static readonly MouseButton[] BUTTONS = Enum.GetValues<MouseButton>();
    private static readonly Encoding UTF8 = new UTF8Encoding(false, true);

    /// <summary>
    /// Freezes one Editor input capture as a detached frame payload. Device connections require
    /// worker-local identities and cannot be encoded by this keyboard, pointer and text contract.
    /// </summary>
    /// <param name="snapshot">
    /// The Editor capture for the next frame.
    /// </param>
    /// <returns>
    /// The encoded input, bounded by the execution frame budget.
    /// </returns>
    public ReadOnlyMemory<byte> Encode(InputSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.devices.Count != 0 || snapshot.deviceChanges.Count != 0)
        {
            throw new NotSupportedException("Frame input cannot contain Editor-local device connections.");
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, UTF8);
        WriteItems(writer, Array.FindAll(KEYS, snapshot.IsKeyDown), WriteKey);
        WriteItems(writer, snapshot.keysPressed, WriteKey);
        WriteItems(writer, snapshot.keysReleased, WriteKey);
        WriteItems(writer, Array.FindAll(BUTTONS, snapshot.IsMouseButtonDown), WriteButton);
        WriteItems(writer, snapshot.mouseButtonsPressed, WriteButton);
        WriteItems(writer, snapshot.mouseButtonsReleased, WriteButton);
        WritePoint(writer, snapshot.mousePosition);
        WritePoint(writer, snapshot.mouseDelta);
        WritePoint(writer, snapshot.scrollDelta);
        writer.Write((int)snapshot.modifiers);
        WriteItems(writer, snapshot.textInput, WriteText);
        WriteItems(writer, snapshot.changes, WriteChange);
        WriteComposition(writer, snapshot.composition);
        RequireBudget(stream.Length);
        return stream.ToArray();
    }

    internal InputSnapshot Decode(
        ReadOnlyMemory<byte> input,
        long frameIndex,
        InputSnapshot? previous = null
    ) {
        if (input.IsEmpty)
        {
            // Autonomous ticks retain continuous state, never key edges, text commits or motion.
            if (previous is null)
            {
                return new InputSnapshot(frameIndex);
            }
            return new InputSnapshot(
                frameIndex,
                keysDown: Array.FindAll(KEYS, previous.IsKeyDown),
                mouseButtonsDown: Array.FindAll(BUTTONS, previous.IsMouseButtonDown),
                mousePosition: previous.mousePosition,
                modifiers: previous.modifiers,
                composition: previous.composition
            );
        }

        RequireBudget(input.Length);
        using MemoryStream stream = MemoryMarshal.TryGetArray(input, out ArraySegment<byte> buffer)
                                    ? new MemoryStream(buffer.Array!, buffer.Offset, buffer.Count, writable: false)
                                    : new MemoryStream(input.ToArray(), writable: false);
        using var reader = new BinaryReader(stream, UTF8);
        var snapshot = new InputSnapshot(
            frameIndex,
            ReadItems(reader, ReadKey),
            ReadItems(reader, ReadKey),
            ReadItems(reader, ReadKey),
            ReadItems(reader, ReadButton),
            ReadItems(reader, ReadButton),
            ReadItems(reader, ReadButton),
            ReadPoint(reader),
            ReadPoint(reader),
            ReadPoint(reader),
            ReadModifiers(reader),
            ReadItems(reader, ReadText),
            ReadItems(reader, ReadChange),
            ReadComposition(reader)
        );
        if (stream.Position != stream.Length)
        {
            throw new InvalidDataException("Frame input contains trailing bytes.");
        }
        return snapshot;
    }

    private static void WriteItems<T>(
        BinaryWriter writer,
        IReadOnlyCollection<T> items,
        Action<BinaryWriter, T> write
    ) {
        writer.Write(RequireCount(items.Count));
        foreach (T item in items)
        {
            write(writer, item);
            RequireBudget(writer.BaseStream.Length);
        }
    }

    private static T[] ReadItems<T>(
        BinaryReader reader,
        Func<BinaryReader, T> read
    ) {
        var items = new T[RequireCount(reader.ReadInt32())];
        for (int index = 0; index < items.Length; index++)
        {
            items[index] = read(reader);
        }
        return items;
    }

    private static void WriteChange(
        BinaryWriter writer,
        InputChange change
    ) {
        writer.Write((int)change.kind);
        writer.Write((int)change.key);
        writer.Write((int)change.button);
        WritePoint(writer, change.position);
        writer.Write((int)change.modifiers);
        writer.Write(change.text is not null);
        if (change.text is { } text)
        {
            WriteText(writer, text);
        }
        WriteComposition(writer, change.composition);
        writer.Write(change.repeat);
    }

    private static InputChange ReadChange(BinaryReader reader)
        => new(
            RequireDefined((InputChangeKind)reader.ReadInt32()),
            ReadKey(reader),
            ReadButton(reader),
            ReadPoint(reader),
            ReadModifiers(reader),
            reader.ReadBoolean() ? ReadText(reader) : null,
            ReadComposition(reader),
            reader.ReadBoolean()
        );

    private static void WriteComposition(
        BinaryWriter writer,
        TextComposition? composition
    ) {
        writer.Write(composition is not null);
        if (composition is { } value)
        {
            WriteText(writer, value.text);
            writer.Write(value.selectionStart);
            writer.Write(value.selectionLength);
        }
    }

    private static TextComposition? ReadComposition(BinaryReader reader)
        => reader.ReadBoolean() ? new TextComposition(ReadText(reader), reader.ReadInt32(), reader.ReadInt32()) : null;

    private static void WriteText(
        BinaryWriter writer,
        string text
    ) {
        RequireBudget(writer.BaseStream.Length + text.Length);
        RequireBudget(writer.BaseStream.Length + UTF8.GetByteCount(text));
        writer.Write(text);
    }

    private static void WritePoint(
        BinaryWriter writer,
        Vector2 point
    ) {
        writer.Write(point.x);
        writer.Write(point.y);
    }

    private static void WriteKey(
        BinaryWriter writer,
        KeyCode key
    ) => writer.Write((int)key);

    private static void WriteButton(
        BinaryWriter writer,
        MouseButton button
    ) => writer.Write((int)button);

    private static Vector2 ReadPoint(BinaryReader reader) => new(reader.ReadSingle(), reader.ReadSingle());

    private static KeyCode ReadKey(BinaryReader reader) => RequireDefined((KeyCode)reader.ReadInt32());

    private static MouseButton ReadButton(BinaryReader reader) => RequireDefined((MouseButton)reader.ReadInt32());

    private static string ReadText(BinaryReader reader)
    {
        int length = reader.Read7BitEncodedInt();
        Stream stream = reader.BaseStream;
        if (length < 0 || length > stream.Length - stream.Position)
        {
            throw new InvalidDataException("Frame input contains a truncated text value.");
        }
        return UTF8.GetString(reader.ReadBytes(length));
    }

    private static T RequireDefined<T>(T value)
        where T : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new InvalidDataException("Frame input contains an unrecognized input value.");
        }
        return value;
    }

    private static KeyModifier ReadModifiers(BinaryReader reader)
    {
        KeyModifier modifiers = (KeyModifier)reader.ReadInt32();
        return (modifiers & ~MODIFIER_MASK) == 0
               ? modifiers
               : throw new InvalidDataException("Frame input contains unrecognized modifier flags.");
    }

    private static int RequireCount(int count)
        => count is >= 0 and <= ITEM_LIMIT
           ? count
           : throw new InvalidDataException("Frame input exceeds its item budget.");

    private static void RequireBudget(long length)
    {
        if (length > ScriptExecutionFrame.INPUT_BYTES_LIMIT)
        {
            throw new InvalidDataException("Frame input exceeds its byte budget.");
        }
    }
}
