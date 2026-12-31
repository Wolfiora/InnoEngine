using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Inno.Assets.Pipeline;
using Inno.Scripting.Api;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

/// <summary>
/// Keeps import data binary inside the authenticated authoring channel. Other requests carry JSON objects.
/// </summary>
internal readonly struct AuthoringImportCodec
{
    private const byte SOURCE = 0;

    internal byte[] EncodeRequest(AuthoringRequest request)
    {
        if (request.source is not { } source)
        {
            return JsonSerializer.SerializeToUtf8Bytes(request);
        }
        var packet = new Packet("source request", ScriptExecutionChannel.MESSAGE_LIMIT);
        packet.Add([SOURCE, request.contribute ? (byte)1 : (byte)0]);
        packet.AddText(request.id!);
        packet.Add(source.persistentID.ToByteArray());
        packet.AddText(source.path);
        packet.AddBytes(source.content);
        packet.Add([source.dependencies is null ? (byte)0 : (byte)1]);
        foreach (AuthoringDependency dependency in source.dependencies ?? [])
        {
            packet.Add(dependency.persistentID.ToByteArray());
            packet.Add(dependency.typeID.ToByteArray());
            packet.AddText(dependency.path);
            packet.AddBytes(dependency.properties);
            packet.AddBytes(dependency.content);
        }
        return packet.Encode();
    }

    internal AuthoringRequest DecodeRequest(byte[] data)
    {
        if (data is not [SOURCE, ..])
        {
            return JsonSerializer.Deserialize<AuthoringRequest>(data)
                   ?? throw new InvalidDataException("Missing authoring request.");
        }
        using var stream = new MemoryStream(data, writable: false);
        using var reader = new BinaryReader(stream);
        stream.Position = 1;
        bool contribute = reader.ReadBoolean();
        string id = Encoding.UTF8.GetString(ReadBytes(reader));
        var persistentID = new Guid(reader.ReadBytes(16));
        string path = Encoding.UTF8.GetString(ReadBytes(reader));
        byte[] content = ReadBytes(reader);
        List<AuthoringDependency>? dependencies = reader.ReadBoolean() ? [] : null;
        while (stream.Position < stream.Length)
        {
            if (dependencies is null) throw new InvalidDataException("Unexpected source dependencies.");
            var dependency = new AuthoringDependency(
                new Guid(reader.ReadBytes(16)),
                new Guid(reader.ReadBytes(16)),
                Encoding.UTF8.GetString(ReadBytes(reader)),
                ReadBytes(reader),
                ReadOptionalBytes(reader)
            );
            dependencies.Add(dependency);
        }
        var source = new AuthoringSource(persistentID, path, content, dependencies?.ToArray());
        return new AuthoringRequest(id: id, source: source, contribute: contribute);
    }

    internal byte[] EncodeResult(AuthoringImportResult result)
    {
        // The enclosing AuthoringResponse adds a one-byte success tag.
        var packet = new Packet("importer response", ScriptExecutionChannel.MESSAGE_LIMIT - 1);
        packet.Add(result.typeID.ToByteArray());
        packet.AddBytes(result.state);
        foreach ((string name, byte[] content) in result.outputs)
        {
            packet.AddText(name);
            packet.AddBytes(content);
        }
        return packet.Encode();
    }

    internal AuthoringImportResult DecodeResult(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        using var reader = new BinaryReader(stream);
        var typeID = new Guid(reader.ReadBytes(16));
        byte[] state = ReadBytes(reader);
        var outputs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        while (stream.Position < stream.Length)
        {
            string name = Encoding.UTF8.GetString(ReadBytes(reader));
            outputs.Add(name, ReadBytes(reader));
        }
        return new AuthoringImportResult(typeID, state, outputs);
    }

    private static byte[] ReadBytes(BinaryReader reader)
        => ReadOptionalBytes(reader) ?? throw new InvalidDataException("Missing import field.");

    private static byte[]? ReadOptionalBytes(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length == -1) return null;
        if (length < 0 || length > reader.BaseStream.Length - reader.BaseStream.Position)
        {
            throw new InvalidDataException("Invalid import field length.");
        }
        return reader.ReadBytes(length);
    }

    // Check the aggregate before allocating or copying the potentially large payload.
    private sealed class Packet(
        string operation,
        int limit
    ) {
        private readonly List<byte[]> m_parts = [];
        private int m_size;

        internal void AddText(string text) => AddBytes(Encoding.UTF8.GetBytes(text));

        internal void AddBytes(byte[]? data)
        {
            var length = new byte[sizeof(int)];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length, data?.Length ?? -1);
            Add(length);
            if (data is not null) Add(data);
        }

        internal void Add(byte[] data)
        {
            if (data.Length > limit - m_size)
            {
                throw new InvalidDataException($"The {operation} exceeds the 64 MiB transfer limit.");
            }
            m_parts.Add(data);
            m_size += data.Length;
        }

        internal byte[] Encode()
        {
            var result = new byte[m_size];
            int offset = 0;
            foreach (byte[] part in m_parts)
            {
                part.CopyTo(result, offset);
                offset += part.Length;
            }
            return result;
        }
    }
}
