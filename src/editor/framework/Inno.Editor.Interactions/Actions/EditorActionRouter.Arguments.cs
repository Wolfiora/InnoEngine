using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorActionRouter
{
    private static byte[] EncodeArgument(
        Type argumentType,
        object argument,
        SerializationRegistry serialization
    ) {
        using SerializationGeneration encoding = serialization.CaptureGeneration();
        if (typeof(ISerializable).IsAssignableFrom(argumentType) && argument.GetType() != argumentType)
        {
            throw new ArgumentException("Structured action arguments require their exact declared concrete type.", nameof(argument));
        }
        return encoding.Encode(writer =>
        {
            if (typeof(ISerializable).IsAssignableFrom(argumentType))
            {
                writer.WriteObject("argument", child => child.WriteProperties((ISerializable)argument));
            }
            else
            {
                writer.Write("argument", argument, argumentType);
            }
        });
    }

    private static object? DecodeArgument(
        Type argumentType,
        ReadOnlySpan<byte> bytes,
        SerializationRegistry serialization
    ) {
        using SerializationGeneration decoding = serialization.CaptureGeneration();
        return decoding.Decode(bytes, reader =>
        {
            if (!typeof(ISerializable).IsAssignableFrom(argumentType))
            {
                return reader.Read("argument", argumentType);
            }
            ISerializable structured = (ISerializable)serialization.GetMetadata(argumentType).CreateInstance();
            reader.ReadObject("argument").RestoreProperties(structured);
            return structured;
        });
    }
}
