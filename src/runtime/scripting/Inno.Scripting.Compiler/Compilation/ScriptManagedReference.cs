using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Microsoft.CodeAnalysis;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Extensibility.Modules;

namespace Inno.Scripting.Compiler;

internal sealed record ScriptManagedReference(
    string name,
    string sourcePath,
    string fingerprint,
    ImmutableArray<byte> image,
    Machine machine,
    IReadOnlyList<string> assemblyReferences
) {
    internal MetadataReference CreateReference() => MetadataReference.CreateFromImage(image, filePath: sourcePath);

    internal void ValidateTarget(
        ScriptAssemblyScope scope,
        string runtimeIdentifier
    ) {
        bool matches = machine == Machine.I386
                       || (machine == Machine.Amd64 && runtimeIdentifier.EndsWith("-x64", StringComparison.Ordinal))
                       || (machine == Machine.Arm64 && runtimeIdentifier.EndsWith("-arm64", StringComparison.Ordinal));
        if (!matches)
        {
            throw new InvalidDataException(
                $"Managed reference '{sourcePath}' targets {machine}, which is incompatible with '{runtimeIdentifier}'."
            );
        }
        if (scope == ScriptAssemblyScope.Runtime && assemblyReferences.Prepend(name).Any(IsEditorAssembly))
        {
            throw new InvalidDataException($"Runtime managed reference '{sourcePath}' uses an Editor presentation assembly.");
        }
    }

    internal static ScriptManagedReference Capture(
        AssetSourceMount mount,
        string localPath
    ) => Capture(mount.Resolve(localPath), new AssetPath(mount.id, localPath).ToString());

    internal static ScriptManagedReference FromPackageAsset(ScriptPackageAsset asset)
        => ReadImage(asset.path, asset.path, asset.image, asset.fingerprint);

    private static ScriptManagedReference Capture(
        string fullPath,
        string path
    ) {
        try
        {
            ImmutableArray<byte> image = ImmutableArray.Create(File.ReadAllBytes(fullPath));
            return ReadImage(fullPath, path, image, Convert.ToHexString(SHA256.HashData(image.AsSpan())));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"Cannot read managed reference '{path}'. {exception.Message}", exception);
        }
    }

    private static ScriptManagedReference ReadImage(
        string fullPath,
        string path,
        ImmutableArray<byte> image,
        string fingerprint
    ) {
        try
        {
            using var reader = new PEReader(image);
            string name = new PortableManagedLibrary().ReadName(reader, path, Path.GetFileNameWithoutExtension(path));
            MetadataReader metadata = reader.GetMetadataReader();
            return new ScriptManagedReference(
                name,
                fullPath,
                fingerprint,
                image,
                reader.PEHeaders.CoffHeader.Machine,
                metadata.AssemblyReferences.Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name)).ToArray()
            );
        }
        catch (BadImageFormatException exception)
        {
            throw new InvalidDataException($"Cannot read managed reference '{path}'. {exception.Message}", exception);
        }
    }

    private static bool IsEditorAssembly(string name)
        => name.StartsWith("Inno.Editor.", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Avalonia", StringComparison.OrdinalIgnoreCase)
           || name.StartsWith("Avalonia.", StringComparison.OrdinalIgnoreCase);
}
