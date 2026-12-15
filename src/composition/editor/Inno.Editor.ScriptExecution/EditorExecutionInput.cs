using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Input;
using Inno.Scripting.Execution;

namespace Inno.Editor.ScriptExecution;

/// <summary>
/// Encodes detached Editor input for one simulation frame.
/// </summary>
public sealed class EditorExecutionInput
{
    private const int ITEM_LIMIT = 1024;
    private const KeyModifier MODIFIER_MASK = KeyModifier.Alt | KeyModifier.Control | KeyModifier.Shift | KeyModifier.Super;
    private static readonly KeyCode[] KEYS = Enum.GetValues<KeyCode>();
    private static readonly MouseButton[] BUTTONS = Enum.GetValues<MouseButton>();
    private static readonly Encoding UTF8 = new UTF8Encoding(false, true);

    /// <summary>
    /// Freezes one Editor input capture as a detached frame payload. Device slots are transport keys,
    /// not identities that the worker can resolve.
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
        DeviceState[] devices =
        [
            .. snapshot.devices.Select(static device => new DeviceState(
                device.instance.runtimeID,
                device.typeID,
                device.controls
            ))
        ];
        DeviceChange[] deviceChanges =
        [
            .. snapshot.deviceChanges.Select(static change => new DeviceChange(
                change.instance.runtimeID,
                change.typeID,
                change.kind,
                change.controlID,
                change.value
            ))
        ];
        return Encode(new Frame(snapshot, devices, deviceChanges));
    }

    internal ReadOnlyMemory<byte> Encode(Frame frame)
    {
        InputSnapshot snapshot = frame.input;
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
        WriteItems(writer, frame.devices, WriteDevice);
        WriteItems(writer, frame.deviceChanges, WriteDeviceChange);
        RequireBudget(stream.Length);
        return stream.ToArray();
    }

    internal Frame Decode(
        ReadOnlyMemory<byte> input,
        long frameIndex,
        Frame? previous = null
    ) {
        if (input.IsEmpty)
        {
            // Autonomous ticks retain continuous state, never key edges, text commits or motion.
            if (previous is not { } last)
            {
                return new Frame(new InputSnapshot(frameIndex), [], []);
            }
            var held = new InputSnapshot(
                frameIndex,
                keysDown: Array.FindAll(KEYS, last.input.IsKeyDown),
                mouseButtonsDown: Array.FindAll(BUTTONS, last.input.IsMouseButtonDown),
                mousePosition: last.input.mousePosition,
                modifiers: last.input.modifiers,
                composition: last.input.composition
            );
            return new Frame(held, last.devices, []);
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
        DeviceState[] devices = ReadItems(reader, ReadDevice);
        if (devices.Select(static device => device.slot).Distinct().Count() != devices.Length)
        {
            throw new InvalidDataException("Frame input repeats a device slot.");
        }
        DeviceChange[] deviceChanges = ReadItems(reader, ReadDeviceChange);
        if (stream.Position != stream.Length)
        {
            throw new InvalidDataException("Frame input contains trailing bytes.");
        }
        return new Frame(snapshot, devices, deviceChanges);
    }

    private static void WriteDevice(
        BinaryWriter writer,
        DeviceState device
    ) {
        writer.Write(RequireSlot(device.slot));
        WriteText(writer, RequireDeviceName(device.typeID));
        writer.Write(RequireCount(device.controls.Count));
        foreach ((string control, double value) in device.controls)
        {
            WriteText(writer, RequireDeviceName(control));
            writer.Write(RequireDeviceValue(value));
        }
    }

    private static DeviceState ReadDevice(BinaryReader reader)
    {
        int slot = RequireSlot(reader.ReadInt32());
        string typeID = RequireDeviceName(ReadText(reader));
        int count = RequireCount(reader.ReadInt32());
        var controls = new Dictionary<string, double>(count, StringComparer.Ordinal);
        for (int index = 0; index < count; index++)
        {
            if (!controls.TryAdd(RequireDeviceName(ReadText(reader)), RequireDeviceValue(reader.ReadDouble())))
            {
                throw new InvalidDataException("Frame input repeats a device control.");
            }
        }
        return new DeviceState(slot, typeID, controls);
    }

    private static void WriteDeviceChange(
        BinaryWriter writer,
        DeviceChange change
    ) {
        writer.Write(RequireSlot(change.slot));
        WriteText(writer, RequireDeviceName(change.typeID));
        writer.Write((int)RequireDefined(change.kind));
        if (change.kind == InputDeviceChangeKind.ValueChanged)
        {
            WriteText(writer, RequireDeviceName(change.control));
            writer.Write(RequireDeviceValue(change.value));
        }
    }

    private static DeviceChange ReadDeviceChange(BinaryReader reader)
    {
        int slot = RequireSlot(reader.ReadInt32());
        string typeID = RequireDeviceName(ReadText(reader));
        InputDeviceChangeKind kind = RequireDefined((InputDeviceChangeKind)reader.ReadInt32());
        return kind == InputDeviceChangeKind.ValueChanged
               ? new DeviceChange(slot, typeID, kind, RequireDeviceName(ReadText(reader)), RequireDeviceValue(reader.ReadDouble()))
               : new DeviceChange(slot, typeID, kind, null, 0);
    }

    private static int RequireSlot(int slot)
        => slot > 0 ? slot : throw new InvalidDataException("Frame input has an invalid device slot.");

    private static string RequireDeviceName(string? value)
        => !string.IsNullOrWhiteSpace(value) ? value : throw new InvalidDataException("Frame input requires a device or control name.");

    private static double RequireDeviceValue(double value)
        => double.IsFinite(value) ? value : throw new InvalidDataException("Frame input has a non-finite device value.");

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

    internal readonly record struct Frame(
        InputSnapshot input,
        DeviceState[] devices,
        DeviceChange[] deviceChanges
    );

    internal readonly record struct DeviceState(
        int slot,
        string typeID,
        IReadOnlyDictionary<string, double> controls
    );

    internal readonly record struct DeviceChange(
        int slot,
        string typeID,
        InputDeviceChangeKind kind,
        string? control,
        double value
    );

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
