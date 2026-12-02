using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using Inno.Rendering;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Encodes one RGBA8 readback as an uncompressed-filter PNG image.
/// </summary>
internal static class EditorPreviewPng
{
    private const int C_CHUNK_OVERHEAD_BYTES = 12;
    private static readonly uint[] CRC_TABLE = CreateCrcTable();

    internal static byte[] Encode(RenderTextureReadbackResult readback)
    {
        RenderTextureDescriptor descriptor = readback.descriptor;
        if (descriptor.format is not (RenderTextureFormat.RGBA8 or RenderTextureFormat.RGBA8Srgb))
        {
            throw new NotSupportedException($"Preview captures support RGBA8 outputs, not {descriptor.format}.");
        }
        int width = descriptor.width;
        int height = descriptor.height;
        int row = width * 4;
        ReadOnlySpan<byte> pixels = readback.data.Span;
        if (readback.rowPitch < row || pixels.Length < (readback.rowPitch * (height - 1)) + row)
        {
            throw new InvalidOperationException("The readback does not contain a complete RGBA8 image.");
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                zlib.WriteByte(0);
                zlib.Write(pixels.Slice(y * readback.rowPitch, row));
            }
        }

        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;
        header[9] = 6;
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var bytes = new byte[checked(signature.Length + header.Length + (3 * C_CHUNK_OVERHEAD_BYTES) + (int)compressed.Length)];
        using var png = new MemoryStream(bytes);
        png.Write(signature);
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(png, "IEND"u8, []);
        return bytes;
    }

    private static void WriteChunk(
        Stream stream,
        ReadOnlySpan<byte> type,
        ReadOnlySpan<byte> data
    ) {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        stream.Write(word);
        stream.Write(type);
        stream.Write(data);
        uint crc = Update(Update(0xFFFF_FFFFu, type), data) ^ 0xFFFF_FFFFu;
        BinaryPrimitives.WriteUInt32BigEndian(word, crc);
        stream.Write(word);
    }

    private static uint Update(
        uint crc,
        ReadOnlySpan<byte> data
    ) {
        foreach (byte value in data)
        {
            crc = CRC_TABLE[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }
        return crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < table.Length; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB8_8320u ^ (c >> 1) : c >> 1;
            }
            table[n] = c;
        }
        return table;
    }
}
