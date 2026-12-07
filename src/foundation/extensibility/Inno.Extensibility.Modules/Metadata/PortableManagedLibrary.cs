using System;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Inno.Extensibility.Modules;

/// <summary>
/// Validates a portable managed library without loading its code.
/// </summary>
public static class PortableManagedLibrary
{
    /// <summary>
    /// Reads the simple name and verifies that it matches the library filename.
    /// </summary>
    /// <param name="reader">
    /// An open reader for the library image.
    /// </param>
    /// <param name="path">
    /// The library path used in diagnostics.
    /// </param>
    /// <param name="fileStem">
    /// The filename without its extension, resolved by the source owner.
    /// </param>
    /// <returns>
    /// The library's managed simple name.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The image is not a portable IL library or has a mismatched name.
    /// </exception>
    public static string ReadName(
        PEReader reader,
        string path,
        string fileStem
    ) {
        ArgumentNullException.ThrowIfNull(reader);
        CorHeader? header = reader.PEHeaders.CorHeader;
        if (!reader.HasMetadata || header is null
            || !reader.PEHeaders.IsDll
            || reader.PEHeaders.CoffHeader.Machine is not (Machine.I386 or Machine.Amd64 or Machine.Arm64)
            || (header.Flags & (CorFlags.ILOnly | CorFlags.Requires32Bit | CorFlags.NativeEntryPoint)) != CorFlags.ILOnly
            || header.ManagedNativeHeaderDirectory.Size != 0
        ) {
            throw new InvalidDataException($"Managed library '{path}' must be a portable IL DLL.");
        }
        MetadataReader metadata = reader.GetMetadataReader();
        if (!metadata.IsAssembly)
        {
            throw new InvalidDataException($"Managed library '{path}' must be a standalone assembly.");
        }
        string name = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        if (name.Length == 0 || !string.Equals(name, fileStem, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Managed library '{path}' must use its assembly name '{name}' as its filename.");
        }
        return name;
    }
}
